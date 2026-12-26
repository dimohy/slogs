# Slogs LLM Wiki プラグインのインストール

「会報の文体をこう変えて」と頼むと、エージェントは今の下書きを直し、次の会報にも使えるルールを非公開の LLM Wiki に保存できます。次のセッションでは最初の依頼を処理する前に、フックがルールを読み込みます。「今回の印刷分だけ」と指定した変更は、その作業にのみ適用されます。

**[Slogs LLM Wiki 1.0.13 をダウンロード（ZIP）](https://slogs.dev/downloads/slogs-llm-wiki-1.0.13.zip)** · Codex、GitHub Copilot CLI、Claude Code 共通

## 1. トークンを準備する

Node.js 18 以降と、お使いのツールの CLI が必要です。Slogs にログインし、**設定 → 接続権限** で **Agent (MCP)** を選択します。名前を入力し、接続権限を作成してトークンをコピーします。同じアカウントで `SLOGS_MCP_TOKEN` を設定済みなら、そのまま利用できます。[接続設定を開く](https://slogs.dev/me/settings#slogs-connection-tokens)

初めて接続するときは、ターミナルの入力内容が表示されない欄にトークンを貼り付けます。以下の設定は現在のターミナルと、そこから起動したアプリにのみ適用されます。繰り返し使う場合は、シークレット管理ツールから同じ名前の環境変数をアプリに渡せます。

**PowerShell**

```powershell
$slogsSecret = Read-Host 'Slogs Agent token' -AsSecureString
$env:SLOGS_MCP_TOKEN = [System.Net.NetworkCredential]::new('', $slogsSecret).Password
$slogsSecret.Dispose()
```

**Bash**

```bash
read -rs -p 'Slogs Agent token: ' SLOGS_MCP_TOKEN
printf '\n'
export SLOGS_MCP_TOKEN
```

## 2. ツールにインストールする

お使いのツールのコマンドを実行します。Slogs 公式マーケットプレイスからインストールすると、フックも追加されます。ダウンロードした版を使う場合は、ZIP を展開したフォルダーで、最初の行の `dimohy/slogs` を `.` に置き換えてください。

**Codex**

```sh
codex plugin marketplace add dimohy/slogs
codex plugin add slogs-llm-wiki@slogs-wiki
```

デスクトップアプリの **設定 → フック** で、回答前に Slogs のルールを読み込むフックと、今回の会話で再利用できる判断を確認するフックの内容を確認し、承認します。ターミナルでは `/hooks` から確認できます。すでに `slogs` サーバーを追加している場合は、`codex mcp list` で接続が重複していないか確認します。

**GitHub Copilot CLI**

```sh
copilot plugin marketplace add dimohy/slogs
copilot plugin install slogs-llm-wiki@slogs-wiki
```

新しい CLI セッションを開始します。`copilot plugin list` でインストール状況を、`copilot mcp list` で `slogs` への接続を確認できます。

**Claude Code**

```sh
claude plugin marketplace add dimohy/slogs
claude plugin install slogs-llm-wiki@slogs-wiki
```

Claude Code で新しいセッションを開始し、`claude mcp list` で `plugin:slogs-llm-wiki:slogs` の接続状態を確認します。

### 更新方法

- **Claude Code** では `/plugin` を開き、**Marketplaces → slogs-wiki** で自動更新を有効にします。対話セッションで最初のメッセージを送ってから、バックグラウンド更新の開始まで最大 10 分かかることがあります。更新は次回起動時に反映されます。すぐに反映するには `/reload-plugins` を実行します。[更新のタイミング](https://code.claude.com/docs/en/plugins/loading#when-auto-update-runs)
- **GitHub Copilot CLI** ではユーザー設定の `extraKnownMarketplaces` にある `slogs-wiki` の `autoUpdate` を `true` にします。自動更新に未対応のバージョンでは `copilot plugin update slogs-llm-wiki@slogs-wiki` を実行します。[プラグインの更新](https://docs.github.com/en/copilot/reference/copilot-cli-reference/cli-plugin-reference)
- **Codex デスクトップ** は起動時に登録済みの Git マーケットプレイスで更新を確認します。すぐに更新するには `codex plugin marketplace upgrade slogs-wiki` を実行し、アプリを再起動してください。更新後は **設定 → フック** を確認します。コマンドが同じでも、プラグインのファイルが変わると両方のフックの再承認を求められる場合があります。[マーケットプレイスのコマンド](https://learn.chatgpt.com/docs/cli/reference#codex-plugin-marketplace) · [フックの承認](https://learn.chatgpt.com/docs/hooks)

ZIP から切り替える場合は、お使いのツールから `slogs-llm-wiki@slogs-wiki` とローカルの `slogs-wiki` マーケットプレイスの登録を削除してから、上記の GitHub マーケットプレイス用コマンドを一度実行します。Slogs の接続権限と非公開の記憶は引き続き使えます。MCP のみ登録済みの場合も、最初に一度プラグインをインストールします。

## 3. 次のセッションで確認する

1. 「サークルの会報のタイトルを『集まりだより』に変えて、本文の各行を ◇ で始めて」と頼みます。
2. 現在の下書きが変わり、エージェントがルールを非公開で保存して読み直したことを確認します。
3. 新しいセッションで、文体を指定せずに「来週の金曜日の定例会を知らせる会報を書いて」と頼みます。最初の下書きのタイトルと各行の先頭を確認します。

## フックが読み込む情報と適用範囲

1.0.2 以降、どのツールでもセッション開始時に個人のルールを取得します。フックは `https://slogs.dev/mcp` で `llm_wiki_session_corrections` を呼び出します。1.0.12 以降、ホストがセッションの UUID を渡すと、フックはそこから `conversationId` を生成して送ります。エージェントは同じ値を使い、元の会話で未処理の修正を再開できます。UUID がなければ、本人のアカウント全体から未処理の修正を取得します。元の UUID や会話の本文、作業フォルダーの名前、ファイルのパスは送りません。個人のルールは会話をまたいで使えます。Codex と Claude Code では、依頼のたびに直前の結果とフィードバックを照らし合わせるようモデルに伝えます。この案内で Slogs への追加通信は発生しません。Copilot CLI はセッション開始時に同じ案内を渡し、依頼のたびに関連ルールの再確認を促す短い文を利用者のパソコン内で付け加えます。

エージェントは最初の結果を関連ルールと照らし合わせ、必要な箇所を直してから回答します。1.0.12 以降のフックは、ルールの一覧を最後まで読み込みます。作業フォルダーに合うルールと共通の好みを優先して選び、残りの枠に最近のルールを入れます。この照合は利用者のパソコン内だけで行います。処理中の受付番号も渡します。ルールの原文と、選ばれなかったルールは、エージェントが MCP で取得します。会話で再利用できる判断が確定したら、エージェントが判断と適用範囲を非公開で保存します。フック自体はフィードバックを分類したり保存したりしません。

1.0.13 以降、Claude Code にはルールのタイトルだけでなく本文も渡します。セッションの開始時と会話の圧縮直後に、共通の好み（`preference` 分類）の現在の本文を最大 9,800 文字まで渡し、入りきらなかった件数も知らせます。会話中に `llm_wiki_read` で読んだルールは、圧縮後に新しいものから最大 8 件を読み直して渡します。

ルールのタイトルにフォルダー名があり、本文にそのフォルダーのパスが書かれている場合は、エージェントがコマンドを実行するかファイルを書き込んだ直後に、そのフォルダーに新しい項目ができたかを確認します。ルールにない場所であれば、本文をもう一度示して移動を促します。コマンドを止めたり、フックがファイルを移動したりすることはありません。確認は利用者のパソコン内で行い、本文を読むときにルールの ID だけを Slogs に送ります。

プラグインのデータフォルダーには、会話中に読んだルールの ID と、ルールのタイトルに含まれるフォルダー名だけを保存します。ルールの本文、会話の内容、コマンド、ファイルのパスは保存も送信もしません。Codex と Copilot CLI のフックは 1.0.12 と同じです。

既存の MCP 接続が別のアカウントや認証方法を使っている場合、または組織がホスト経由の接続だけを許可している場合は、アプリの起動前に環境変数 `SLOGS_WIKI_HOOK_MODE=host` を設定します。フックは直接接続せず、既存の MCP で確認するタイミングをエージェントに伝えます。自動取得を止めるにはプラグインかフックを無効にします。MCP ツールを無効にするだけでは、フック単独の取得は続きます。

自動取得に失敗すると、エージェントに通知されます。ツールのプロセスにトークンが渡っているか、既存の MCP 接続で非公開の一覧を読み込めるかを確認してください。

## アンインストール

お使いのツールに対応するコマンドを一つだけ実行し、新しいセッションを開始します。

```sh
codex plugin remove slogs-llm-wiki@slogs-wiki
copilot plugin uninstall slogs-llm-wiki@slogs-wiki
claude plugin uninstall slogs-llm-wiki@slogs-wiki
```

インストール形式とフックの実行時期については各製品の公式ドキュメントをご覧ください。[Codex プラグイン](https://developers.openai.com/plugins/build/plugins) · [GitHub Copilot CLI プラグイン](https://docs.github.com/en/copilot/reference/copilot-cli-reference/cli-plugin-reference) · [Claude Code プラグイン](https://code.claude.com/docs/en/plugins-reference)
