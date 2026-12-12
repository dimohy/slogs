"""Check the public search signals of the Slogs forum and blog."""

from collections import Counter
from concurrent.futures import ThreadPoolExecutor
from html.parser import HTMLParser
import json
import re
from urllib.parse import parse_qs, urlsplit, urlunsplit
from urllib.request import Request, urlopen
from xml.etree import ElementTree


FORUM = "https://slogs.dev"
BLOG = "https://space.slogs.dev"
LANGUAGES = {"ko", "en", "zh-Hans", "ja"}
SITEMAP = "{http://www.sitemaps.org/schemas/sitemap/0.9}"
ALTERNATE = "{http://www.w3.org/1999/xhtml}link"


class Page(HTMLParser):
    def __init__(self, html):
        super().__init__()
        self.canonical = []
        self.alternates = {}
        self.markdown = []
        self.robots = []
        self.languages = set()
        self.feed(html)

    def handle_starttag(self, tag, attributes):
        attrs = dict(attributes)
        if tag == "link" and attrs.get("rel") == "canonical":
            self.canonical.append(attrs.get("href"))
        if tag == "link" and attrs.get("rel") == "alternate" and attrs.get("hreflang"):
            self.alternates[attrs["hreflang"]] = attrs.get("href")
        if tag == "link" and attrs.get("rel") == "alternate" and attrs.get("type") == "text/markdown":
            self.markdown.append(attrs.get("href"))
        if tag == "meta" and attrs.get("name") in {"robots", "googlebot"}:
            self.robots.append(attrs.get("content", ""))
        if tag in {"article", "h1"} and attrs.get("lang"):
            self.languages.add(attrs["lang"])


def require(condition, url, reason):
    if not condition:
        raise ValueError(f"{url}: {reason}")


def get(url, method="GET", user_agent="Slogs-Public-Search-Check/1.0"):
    request = Request(url, method=method, headers={"User-Agent": user_agent})
    with urlopen(request, timeout=15) as response:
        require(response.status == 200 and response.url == url, url, f"HTTP {response.status}, final URL {response.url}")
        return response.read().decode("utf-8"), response.headers


def same_origin(url, origin):
    target = urlsplit(url)
    base = urlsplit(origin)
    return (target.scheme, target.netloc) == (base.scheme, base.netloc)


def sitemap_entries(url, origin, visited):
    require(same_origin(url, origin) and url not in visited, url, "invalid or repeated sitemap URL")
    visited.add(url)
    xml = ElementTree.fromstring(get(url)[0])
    if xml.tag == SITEMAP + "sitemapindex":
        for item in xml:
            yield from sitemap_entries(item.findtext(SITEMAP + "loc"), origin, visited)
        return
    require(xml.tag == SITEMAP + "urlset", url, "expected a sitemap urlset")
    for entry in xml:
        editions = {item.attrib["hreflang"]: item.attrib["href"] for item in entry.findall(ALTERNATE)}
        yield entry.findtext(SITEMAP + "loc"), editions


def allows(url, robots):
    target = urlsplit(url)
    path = target.path + ("?" + target.query if target.query else "")
    matches = []
    for line in robots.splitlines():
        field, _, value = line.partition("#")[0].partition(":")
        value = value.strip()
        if field not in {"Allow", "Disallow"} or not value:
            continue
        pattern = value.removesuffix("$")
        regex = re.escape(pattern).replace(r"\*", ".*")
        if re.match(regex + (r"\Z" if value.endswith("$") else ""), path):
            matches.append((len(pattern.replace("*", "")), field == "Allow"))
    return max(matches, default=(0, True))[1]


def markdown_url(url):
    parts = urlsplit(url)
    return urlunsplit(parts._replace(path=parts.path + ".md"))


def verify_page(url, editions, robots, language, load=get, article=False):
    html, headers = load(url)
    page = Page(html)
    require(allows(url, robots), url, "robots.txt blocks this public address")
    require(page.canonical == [url], url, f"unexpected canonical URL {page.canonical}")
    require("noindex" not in ", ".join([*page.robots, headers.get("X-Robots-Tag", "")]).lower(), url, "noindex")
    require(page.alternates == editions, url, "HTML and sitemap hreflang links differ")
    if language:
        require(language in page.languages, url, f"missing {language} content language")
    if article:
        edition_url = url
        if editions:
            page_languages = set(editions).intersection(page.languages)
            require(len(page_languages) == 1, url, "cannot identify the public article language")
            language = next(iter(page_languages))
            edition_url = editions[language]
        doc_url = markdown_url(edition_url)
        require(page.markdown == [doc_url], url, "missing or inconsistent Markdown link in HTML")
        body, headers = load(doc_url)
        require(allows(doc_url, robots), doc_url, "robots.txt blocks this Markdown address")
        require(headers.get_content_type() == "text/markdown", doc_url, "expected Markdown content")
        require(f"<{edition_url}>; rel=\"canonical\"" in ", ".join(headers.get_all("Link", [])),
                doc_url, "Markdown canonical does not point to its HTML edition")
        if language:
            require(headers.get("Content-Language") == language, doc_url, "wrong Markdown response language")
            require(f"- Language: {language}" in body.splitlines(), doc_url, "wrong Markdown body language")
        require(body.startswith("# ") and "## " in body, doc_url, "missing Markdown title or body")


def verify_discovery(origin, article_urls):
    guide_url = origin + "/llms.txt"
    guide, _ = get(guide_url)
    full, _ = get(origin + "/llms-full.txt")
    require(get(origin + "/.well-known/llms.txt")[0] == guide, guide_url, "well-known guide differs")
    require(get(origin + "/.well-known/llms-full.txt")[0] == full, guide_url, "well-known collection differs")
    declared_urls = set(re.findall(r"\]\((https://[^\s)]+)\)", guide))
    article_markdown = {markdown_url(url) for url in article_urls}
    require(declared_urls & article_markdown, guide_url, "no public article Markdown links in the guide")
    require(f"Canonical site: {origin}/" in guide and f"Canonical site: {origin}/" in full,
            guide_url, "guide or collection identifies the wrong site")
    for link in declared_urls.intersection(article_markdown):
        require(link in full, link, "article listed in guide is absent from full collection")

    rss_url = origin + "/feed.xml"
    rss = ElementTree.fromstring(get(rss_url)[0])
    require(get(origin + "/rss.xml")[0] == get(rss_url)[0], rss_url, "RSS alias differs")
    atom_url = origin + "/atom.xml"
    atom = ElementTree.fromstring(get(atom_url)[0])
    namespace = "{http://www.w3.org/2005/Atom}"
    json_url = origin + "/feed.json"
    feed = json.loads(get(json_url)[0])
    require(feed["home_page_url"] == origin + "/" and feed["feed_url"] == json_url, json_url, "wrong feed host")
    rss_items = [item.findtext("link") for item in rss.findall("./channel/item")]
    atom_items = [entry.find(namespace + 'link[@type="text/html"]').attrib["href"]
                  for entry in atom.findall(namespace + "entry")]
    json_items = [item["url"] for item in feed["items"]]
    require(json_items and rss_items == atom_items == json_items, origin, "RSS, Atom and JSON Feed disagree")
    require(set(json_items) <= article_urls, origin, "feed links are outside the public article sitemap")
    for item in feed["items"]:
        require(item["_markdown_url"] == markdown_url(item["url"]), item["url"], "feed points to the wrong Markdown")
        require(item["id"] == item["url"].split("?")[0], item["url"], "feed item identity changed with language edition")
    _, home_headers = get(origin + "/")
    title = "Slogs Forum" if origin == FORUM else "slogs public knowledge-log feed"
    link_header = ", ".join(home_headers.get_all("Link", []))
    require(all(f'title="{title} {format_name}"' in link_header for format_name in ("RSS", "Atom", "JSON")),
            origin, "feed discovery identifies the wrong site")

    sample = feed["items"][0]
    for agent in ("Googlebot", "bingbot", "OAI-SearchBot", "Claude-SearchBot", "PerplexityBot"):
        page, _ = get(sample["url"], user_agent=agent)
        require(Page(page).canonical == [sample["url"]], sample["url"], f"canonical differs for {agent}")
        _, headers = get(sample["_markdown_url"], method="HEAD", user_agent=agent)
        require(headers.get_content_type() == "text/markdown", sample["_markdown_url"], f"Markdown HEAD failed for {agent}")
    print(f"{origin}: AI guide, full Markdown, and {len(json_items)} feed items passed.")


def verify_site(origin, post_prefix, workers):
    robots, _ = get(origin + "/robots.txt")
    sitemap = origin + "/sitemap.xml"
    agents = [line.strip() for line in robots.splitlines() if line.lower().startswith("user-agent:")]
    require(agents == ["User-agent: *"], origin, "expected the shared robots.txt policy for all crawlers")
    require(f"Sitemap: {sitemap}" in robots.splitlines(), origin, "robots.txt does not advertise its sitemap")
    require(not allows(origin + "/me/settings", robots), origin, "private settings are not blocked in robots.txt")
    entries = list(sitemap_entries(sitemap, origin, set()))
    urls = dict(entries)
    require(len(urls) == len(entries), sitemap, "duplicate sitemap URL")
    languages = Counter()
    checks = []
    article_urls = set()
    for url, editions in entries:
        require(same_origin(url, origin), url, f"sitemap entry is outside {origin}")
        require(all(link in urls and urls[link] == editions for link in editions.values()), url, "missing reciprocal hreflang")
        parsed = urlsplit(url)
        language = parse_qs(parsed.query).get("lang", [None])[0]
        article = parsed.path.startswith(post_prefix) and parsed.path.count("/") >= 2
        if article:
            article_urls.add(url)
        if language and article:
            require(editions.get(language) == url, url, "missing self hreflang on the language edition")
            languages[language] += 1
        checks.append((url, editions, robots, language, get, article))
    require(LANGUAGES <= languages.keys(), origin, f"missing published editions {sorted(LANGUAGES - languages.keys())}")
    list(workers.map(lambda args: verify_page(*args), checks))
    print(f"{origin}: {len(entries)} public URLs passed. Language editions: {dict(sorted(languages.items()))}")
    verify_discovery(origin, article_urls)


if __name__ == "__main__":
    with ThreadPoolExecutor(max_workers=5) as pool:
        verify_site(FORUM, "/forum/t/", pool)
        verify_site(BLOG, "/@", pool)
