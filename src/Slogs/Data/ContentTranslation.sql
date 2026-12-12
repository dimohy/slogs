-- Only identifiers are queued. The worker checks visibility and reads the current
-- source immediately before inference and again under a row lock before publishing.
CREATE TABLE IF NOT EXISTS slogs_translation_queue (
    kind text NOT NULL, source_id text NOT NULL, revision uuid NOT NULL DEFAULT gen_random_uuid(),
    queued_at timestamptz NOT NULL DEFAULT now(), available_at timestamptz NOT NULL DEFAULT now(),
    attempts integer NOT NULL DEFAULT 0, last_error text,
    PRIMARY KEY(kind, source_id)
);
CREATE INDEX IF NOT EXISTS slogs_translation_due ON slogs_translation_queue (available_at, queued_at);
CREATE TABLE IF NOT EXISTS slogs_translation_settings (
    singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton), enabled boolean NOT NULL DEFAULT true,
    chat_model text NOT NULL DEFAULT 'gpt-6-luna', publication_model text NOT NULL DEFAULT 'gpt-6.1-terra',
    models text[] NOT NULL DEFAULT ARRAY[]::text[], version bigint NOT NULL DEFAULT 1
);
INSERT INTO slogs_translation_settings(singleton) VALUES(true) ON CONFLICT DO NOTHING;
ALTER TABLE "Posts" ADD COLUMN IF NOT EXISTS "MachineEdition" boolean NOT NULL DEFAULT false;
ALTER TABLE "ForumTopics" ADD COLUMN IF NOT EXISTS "MachineEdition" boolean NOT NULL DEFAULT false;
ALTER TABLE "Posts" ADD COLUMN IF NOT EXISTS "MachineLanguage" boolean NOT NULL DEFAULT false;
ALTER TABLE "ForumTopics" ADD COLUMN IF NOT EXISTS "MachineLanguage" boolean NOT NULL DEFAULT false;

CREATE OR REPLACE FUNCTION slogs_enqueue_translation(k text, id text) RETURNS void LANGUAGE sql AS $$
    INSERT INTO slogs_translation_queue(kind, source_id) VALUES(k, id)
    ON CONFLICT(kind, source_id) DO UPDATE SET revision=gen_random_uuid(), queued_at=now(),
        available_at=now(), attempts=0, last_error=NULL
$$;

CREATE OR REPLACE FUNCTION slogs_translate_publication() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE k text := TG_ARGV[0]; unavailable boolean;
BEGIN
    IF current_setting('slogs.translating', true) = 'yes' THEN
        IF TG_OP='DELETE' THEN RETURN OLD; END IF;
        RETURN NEW;
    END IF;
    IF TG_OP='DELETE' THEN
        DELETE FROM slogs_translation_queue WHERE kind=k AND source_id=OLD."Id"::text;
        IF OLD."TranslationOfId" IS NULL THEN
            EXECUTE format('DELETE FROM %I WHERE "TranslationOfId"=$1 AND "MachineEdition"', TG_TABLE_NAME) USING OLD."Id";
        END IF;
        RETURN OLD;
    END IF;
    IF NEW."TranslationOfId" IS NOT NULL THEN
        DELETE FROM slogs_translation_queue WHERE kind=k AND source_id=NEW."Id"::text;
        -- Once an author edits a machine edition, subsequent source edits must leave it alone.
        IF TG_OP='UPDATE' AND (NEW."Title",NEW."Body") IS DISTINCT FROM (OLD."Title",OLD."Body") THEN
            NEW."MachineEdition" := false;
        ELSIF TG_OP='UPDATE' AND k='log' THEN
            IF NEW."Summary" IS DISTINCT FROM OLD."Summary" THEN NEW."MachineEdition" := false; END IF;
        END IF;
        RETURN NEW;
    END IF;
    IF k='log' THEN unavailable:=NEW."IsDraft"; ELSE unavailable:=NEW."Hidden"; END IF;
    IF TG_OP='UPDATE' THEN
        IF OLD."MachineLanguage" THEN
            IF NEW."Language" IS DISTINCT FROM OLD."Language" THEN
                NEW."MachineLanguage":=false;
            ELSIF (NEW."Title", NEW."Body") IS DISTINCT FROM (OLD."Title", OLD."Body") THEN
                NEW."Language":=NULL;
                NEW."MachineLanguage":=false;
            END IF;
        END IF;
        IF k='log' THEN
            IF NEW."IsDraft" IS DISTINCT FROM OLD."IsDraft" THEN
                UPDATE "Posts" SET "IsDraft"=unavailable WHERE "TranslationOfId"=NEW."Id" AND "MachineEdition";
            END IF;
        ELSIF NEW."Hidden" IS DISTINCT FROM OLD."Hidden" THEN
            UPDATE "ForumTopics" SET "Hidden"=unavailable WHERE "TranslationOfId"=NEW."Id" AND "MachineEdition";
        END IF;
    END IF;
    IF unavailable THEN
        DELETE FROM slogs_translation_queue WHERE kind=k AND source_id=NEW."Id"::text;
    ELSE
        PERFORM slogs_enqueue_translation(k,NEW."Id"::text);
        IF TG_OP='UPDATE' AND k='log' THEN
            IF OLD."IsDraft" THEN
                PERFORM slogs_enqueue_translation('comment',c."Id"::text) FROM "Comments" c WHERE c."PostId"=NEW."Id";
            END IF;
        ELSIF TG_OP='UPDATE' AND k='forum' THEN
            IF OLD."Hidden" THEN
                PERFORM slogs_enqueue_translation('reply',r."Id"::text) FROM "ForumReplies" r WHERE r."TopicId"=NEW."Id";
            END IF;
        END IF;
    END IF;
    RETURN NEW;
END $$;

CREATE OR REPLACE FUNCTION slogs_translate_message() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE k text := TG_ARGV[0]; eligible boolean := true;
BEGIN
    IF TG_OP='DELETE' THEN
        DELETE FROM slogs_translation_queue WHERE kind=k AND source_id=OLD."Id"::text;
        RETURN OLD;
    END IF;
    IF k='chat' THEN eligible:=NEW."Text"<>'';
    ELSIF k='comment' THEN
        SELECT NOT p."IsDraft" INTO eligible FROM "Posts" p WHERE p."Id"=NEW."PostId";
    ELSE
        SELECT NOT t."Hidden" INTO eligible FROM "ForumTopics" t WHERE t."Id"=NEW."TopicId";
    END IF;
    NEW."EditionsJson":=NULL;
    IF eligible THEN PERFORM slogs_enqueue_translation(k,NEW."Id"::text); END IF;
    RETURN NEW;
END $$;

CREATE OR REPLACE TRIGGER queue_log_translation BEFORE INSERT OR UPDATE OF "Title","Body","Summary","TagsJson","SeriesJson","IsDraft","TranslationOfId","Language" OR DELETE
    ON "Posts" FOR EACH ROW EXECUTE FUNCTION slogs_translate_publication('log');
CREATE OR REPLACE TRIGGER queue_forum_translation BEFORE INSERT OR UPDATE OF "Title","Body","Hidden","TranslationOfId","Language" OR DELETE
    ON "ForumTopics" FOR EACH ROW EXECUTE FUNCTION slogs_translate_publication('forum');
CREATE OR REPLACE TRIGGER queue_reply_translation BEFORE INSERT OR UPDATE OF "Body" OR DELETE
    ON "ForumReplies" FOR EACH ROW EXECUTE FUNCTION slogs_translate_message('reply');
CREATE OR REPLACE TRIGGER queue_comment_translation BEFORE INSERT OR UPDATE OF "Content" OR DELETE
    ON "Comments" FOR EACH ROW EXECUTE FUNCTION slogs_translate_message('comment');
CREATE OR REPLACE TRIGGER queue_chat_translation BEFORE INSERT OR UPDATE OF "Text" OR DELETE
    ON "ChatMessages" FOR EACH ROW EXECUTE FUNCTION slogs_translate_message('chat');

CREATE OR REPLACE FUNCTION slogs_translate_profile_or_wiki() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE k text := TG_ARGV[0]; id text; eligible boolean;
BEGIN
    IF TG_OP='DELETE' THEN
        IF k='profile' THEN id:=OLD."UserName"; ELSE id:=OLD."Id"::text; END IF;
        DELETE FROM slogs_translation_queue WHERE kind=k AND source_id=id;
        RETURN OLD;
    END IF;
    IF k='profile' THEN id:=NEW."UserName"; eligible:=NEW."Bio"<>'';
    ELSE id:=NEW."Id"::text; eligible:=NEW."IsPublic"; END IF;
    NEW."EditionsJson":=NULL;
    IF eligible THEN PERFORM slogs_enqueue_translation(k,id);
    ELSE DELETE FROM slogs_translation_queue WHERE kind=k AND source_id=id; END IF;
    RETURN NEW;
END $$;
CREATE OR REPLACE TRIGGER queue_profile_translation BEFORE INSERT OR UPDATE OF "Bio" OR DELETE
    ON "Users" FOR EACH ROW EXECUTE FUNCTION slogs_translate_profile_or_wiki('profile');
CREATE OR REPLACE TRIGGER queue_wiki_translation BEFORE INSERT OR UPDATE OF "IsPublic","Title","Summary","Content","TagsJson" OR DELETE
    ON "LlmWikiEntries" FOR EACH ROW EXECUTE FUNCTION slogs_translate_profile_or_wiki('wiki');

-- Seed existing public writing once, after new-write triggers are installed.
ALTER TABLE slogs_translation_settings ADD COLUMN IF NOT EXISTS history_queued boolean NOT NULL DEFAULT false;
WITH seed AS (UPDATE slogs_translation_settings SET history_queued=true WHERE NOT history_queued RETURNING 1)
INSERT INTO slogs_translation_queue(kind,source_id)
SELECT kind,id FROM seed CROSS JOIN (
    SELECT 'log' kind,"Id"::text id FROM "Posts" WHERE NOT "IsDraft" AND "TranslationOfId" IS NULL
    UNION ALL SELECT 'forum',"Id"::text FROM "ForumTopics" WHERE NOT "Hidden" AND "TranslationOfId" IS NULL
    UNION ALL SELECT 'comment',c."Id"::text FROM "Comments" c JOIN "Posts" p ON p."Id"=c."PostId" WHERE NOT p."IsDraft"
    UNION ALL SELECT 'reply',r."Id"::text FROM "ForumReplies" r JOIN "ForumTopics" p ON p."Id"=r."TopicId" WHERE NOT p."Hidden"
    UNION ALL SELECT 'chat',"Id"::text FROM "ChatMessages" WHERE "Text"<>''
    UNION ALL SELECT 'profile',"UserName" FROM "Users" WHERE "Bio"<>''
    UNION ALL SELECT 'wiki',"Id"::text FROM "LlmWikiEntries" WHERE "IsPublic"
) history ON CONFLICT DO NOTHING;
