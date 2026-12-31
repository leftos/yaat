# /// script
# requires-python = ">=3.13"
# dependencies = ["beautifulsoup4>=4.12"]
# ///
"""Refresh the local Markdown copy of FAA Order JO 7110.65 and the Pilot/Controller Glossary.

Reads the edition the FAA publishes as HTML, converts every section, both appendices, the Explanation
of Changes and the glossary, checks that nothing was lost, and only then writes the files. A failed
check writes nothing and exits 1.

    uv run tools/refresh-faa-7110.py                  # fetch what the cache lacks, convert, check, write
    uv run tools/refresh-faa-7110.py --check          # is the site's edition the one INDEX.md names? 0 yes, 10 no
    uv run tools/refresh-faa-7110.py --cache <dir>    # keep the fetched pages somewhere else

Only the index is read from the site on every run. The cache records the edition its pages came from, and
a cache of another edition or change is refused until its folder is emptied.
"""

from __future__ import annotations

import argparse
import re
import sys
import time
import urllib.error
import urllib.request
from collections import Counter
from collections.abc import Callable, Iterator
from dataclasses import dataclass, field
from datetime import datetime
from itertools import pairwise, zip_longest
from pathlib import Path
from urllib.parse import urljoin, urlsplit

from bs4 import BeautifulSoup, Comment, NavigableString, Tag

SITE = "https://www.faa.gov/air_traffic/publications/atpubs/"
ORDER = "atc_html"
GLOSSARY = "pcg_html"
USER_AGENT = "docs-refresh/1.0"
PAUSE_SECONDS = 1.0
REPO = Path(__file__).resolve().parents[1]
DEFAULT_OUT = REPO / ".claude" / "reference" / "faa" / "7110.65"
DEFAULT_CACHE = REPO / ".tmp" / "faa"
EXIT_FAILED = 1
EXIT_NEWER = 10
RECORD = "edition.txt"

HYPHEN = "\u2010"
NB_HYPHEN = "\u2011"
EN_DASH = "\u2013"
MINUS = "\u2212"
DASHES = f"{HYPHEN}{NB_HYPHEN}{EN_DASH}{MINUS}"
PARAGRAPH_NUMBER = re.compile(rf"(?<![\d{DASHES}-])(\d+)[{DASHES}-](\d+)[{DASHES}-](\d+)(?!\d)")
HEADING_NUMBER = re.compile(r"(\d+-\d+-\d+)\.")
EN_SPACE = "\u2002"
SPACES = re.compile(r"[ \t\r\n]+")
LIST_MARKER = re.compile(r"^ *- \S+ ", re.MULTILINE)
LINK = re.compile(r"\[((?:[^\[\]]|\[[^\]]*\])*)\]\([^)\s]*\)")
AUTOLINK = re.compile(r"<(https?://[^>\s]*)>")
HEADING = re.compile(r"^#{2,4} ", re.MULTILINE)
START = "\u00b6"
TOKEN = re.compile(rf"{START}|[^\W_]+|[^\w\s{DASHES}*|\\\[\]().,:;'\"\u2018\u2019\u201c\u201d#-]")
# The six levels of the site's css/atc-lists.css, and the one level of the glossary's pcg_styles.css that is not its list's type.
LEVEL_MARKERS = {
    "level-one": "a.",
    "level-two": "1.",
    "level-three": "(a)",
    "level-four": "(1)",
    "level-five": "[a]",
    "level-six": "[1]",
    "glossary-sub-list-3": "(a)",
}
BLOCK_TAGS = ("p", "ol", "ul", "li", "table", "figure", "aside", "div", "article", "section", "h1", "h2", "h3", "h4")


class RefreshError(Exception):
    """The site could not be read, or a page is not in the form this converter knows."""


@dataclass(frozen=True)
class Edition:
    order: str
    effective: str
    change: str

    def line(self) -> str:
        return f"Edition: JO {self.order} ({self.change}), effective {self.effective}. Source: {SITE}{ORDER}/"


@dataclass
class Page:
    """One converted page: its Markdown title lines and body, with the HTML body they came from."""

    file_name: str
    title: str
    body: str
    source: Tag
    chapter: str = ""
    paragraphs: list[str] = field(default_factory=list)

    def text(self) -> str:
        return f"{self.title}\n\n{self.body}\n"


@dataclass(frozen=True)
class Block:
    kind: str
    text: str


def plain_numbers(text: str) -> str:
    """Write paragraph, figure and table numbers with "-", whichever dash the site used, and keep a real minus sign."""
    text = PARAGRAPH_NUMBER.sub(r"\1-\2-\3", text)
    return re.sub(rf"(?<=\w){MINUS}|{MINUS}(?!\d)", "-", text)


def plain_title(text: str) -> str:
    return re.sub(rf"[{HYPHEN}{NB_HYPHEN}{MINUS}]", "-", SPACES.sub(" ", text)).strip()


def numbered_title(text: str) -> str:
    """Set a title off from its number with an en space, as the FAA's headings have always been copied here."""
    return re.sub(r"^((?:Section |Chapter |Appendix )?[\dA-Z-]+\.) ", rf"\1{EN_SPACE}", plain_title(plain_numbers(text)))


def local_target(href: str) -> str:
    """Point a link at the local file of the page it names; any other link stays on the web."""
    url = urlsplit(urljoin(f"{SITE}{ORDER}/", href))
    if not url.path.startswith(urlsplit(f"{SITE}{ORDER}/").path):
        return web_target(url.geturl())
    return local_name(url.path.rsplit("/", 1)[-1]) or web_target(url.geturl())


def web_target(address: str) -> str:
    """Encode what would end a Markdown link early."""
    return address.replace(" ", "%20").replace("(", "%28").replace(")", "%29")


def local_name(page: str) -> str | None:
    if page == "chap0_section_0.html":
        return "explanation_of_changes.md"
    if match := re.fullmatch(r"chap(\d+)_section_(\d+)\.html", page):
        return f"chap{int(match[1]):02}_sec{int(match[2]):02}.md"
    if match := re.fullmatch(r"(appendix_[a-z])\.html", page):
        return f"{match[1]}.md"
    return None


def has_blocks(tag: Tag) -> bool:
    return tag.name in BLOCK_TAGS or tag.find(BLOCK_TAGS) is not None


# ---- inline text -----------------------------------------------------------------------------------


def emphasised(mark: str, inner: str) -> str:
    """Wrap text in an emphasis mark, leaving the spaces at its ends outside it."""
    core = inner.strip()
    if not core or core.startswith(mark):
        return inner
    start = inner.index(core)
    return f"{inner[:start]}{mark}{core}{mark}{inner[start + len(core) :]}"


def inline_link(tag: Tag, inner: str) -> str:
    href, label = str(tag.get("href") or ""), inner.strip()
    if not href or not label:
        return inner
    return f"<{href}>" if tag.get_text(strip=True) == href else f"[{label}]({local_target(href)})"


def inline_tag(tag: Tag) -> str:
    if tag.name == "br":
        return "\n"
    if tag.name == "img":
        return f"[Image: {tag.get('alt') or tag.get('src')}]"
    inner = "".join(inline(child) for child in tag.children)
    match tag.name:
        case "strong" | "b":
            return emphasised("**", inner)
        case "em" | "i":
            return emphasised("*", inner)
        case "a":
            return inline_link(tag, inner)
        case _:
            return inner


def inline(node: object) -> str:
    if isinstance(node, Comment):
        return ""
    if isinstance(node, NavigableString):
        return re.sub(r"([*_])", r"\\\1", SPACES.sub(" ", str(node)))
    return inline_tag(node) if isinstance(node, Tag) else ""


def tidy(text: str) -> str:
    lines = [re.sub(r" +", " ", line).strip(" ") for line in plain_numbers(text).split("\n")]
    return "\n".join(line for line in lines if line)


# ---- blocks ----------------------------------------------------------------------------------------


def blocks(parent: Tag) -> list[Block]:
    """Convert a container's children, gathering each run of loose text into one text block."""
    found: list[Block] = []
    run: list[str] = []

    def close_run() -> None:
        if text := tidy("".join(run)):
            found.append(Block("text", text))
        run.clear()

    for child in parent.children:
        if isinstance(child, Tag) and has_blocks(child):
            close_run()
            found.extend(block(child))
        else:
            run.append(inline(child))
    close_run()
    return found


def block(tag: Tag) -> list[Block]:
    converters: dict[str, Callable[[Tag], list[Block]]] = {
        "ol": numbered_list,
        "ul": bulleted_list,
        "table": table,
        "figure": figure,
        "h4": heading,
    }
    if tag.name in converters:
        return converters[tag.name](tag)
    if tag.name == "aside":
        return box(tag)
    return blocks(tag)


def heading(tag: Tag) -> list[Block]:
    return [Block("heading", f"#### {numbered_title(tag.get_text())}")]


def box(tag: Tag) -> list[Block]:
    """Convert a NOTE, EXAMPLE, PHRASEOLOGY, REFERENCE or INTERPRETATION box."""
    title, content = tag.select_one(".block-title"), tag.select_one(".block-content")
    if title is None or content is None:
        return blocks(tag)
    return [Block("box", f"{plain_title(title.get_text())}\n\n{join(blocks(content))}")]


def figure(tag: Tag) -> list[Block]:
    number, title = tag.select_one(".fig-number"), tag.select_one(".fig-title")
    if number is None:
        raise RefreshError(f"a figure has no FIG number: {tag.get_text(' ', strip=True)[:80]}")
    caption = [tidy(inline(part)) for part in (number, title) if part is not None]
    return [Block("figure", "\n".join(caption))]


def indented(text: str, width: int) -> str:
    return "\n".join(f"{' ' * width}{line}" if line else "" for line in text.split("\n"))


def letter(number: int) -> str:
    """Count a, b, ... z, aa, ab, as a browser does."""
    text = ""
    while number:
        number, rest = divmod(number - 1, 26)
        text = chr(ord("a") + rest) + text
    return text


def list_markers(tag: Tag) -> list[str]:
    """Number a list as the FAA's style sheet does: by the class of the list, whatever its depth or its type attribute."""
    classes = [str(name) for name in tag.get("class") or []]
    form = next((LEVEL_MARKERS[name] for name in classes if name in LEVEL_MARKERS), None)
    if form is None and "glossary-sub-list" in classes:
        form = f"{tag.get('type')}."
    if form is None or not {"a", "1"} & set(form):
        raise RefreshError(f"a list has no level this converter knows: {classes}: {tag.get_text(' ', strip=True)[:80]}")
    count = len(tag.find_all("li", recursive=False))
    return [form.replace("1", str(number)) if "1" in form else form.replace("a", letter(number)) for number in range(1, count + 1)]


def list_item(marker: str, tag: Tag) -> str:
    """Write an item as a bullet that starts with its marker; what the item holds is indented to stay in it."""
    parts = blocks(tag)
    if parts and parts[0].kind == "text":
        parts[0] = Block("text", f"{marker} {parts[0].text}".strip())
    elif marker:
        parts.insert(0, Block("text", marker))
    return "- " + indented(join(parts, in_item=True), 2).lstrip(" ")


def numbered_list(tag: Tag) -> list[Block]:
    items = tag.find_all("li", recursive=False)
    return [Block("list", "\n".join(list_item(marker, item) for marker, item in zip(list_markers(tag), items, strict=True)))]


def bulleted_list(tag: Tag) -> list[Block]:
    return [Block("list", "\n".join(list_item("", item) for item in tag.find_all("li", recursive=False)))]


def separator(before: Block, after: Block, in_item: bool) -> str:
    if in_item and before.kind == "text" and after.kind == "list":
        return "\n"
    if before.kind in ("box", "figure") and after.kind in ("box", "figure"):
        return "\n\n\n"
    return "\n\n"


def join(parts: list[Block], in_item: bool = False) -> str:
    text = parts[0].text if parts else ""
    for before, after in pairwise(parts):
        text += separator(before, after, in_item) + after.text
    return text


# ---- tables ----------------------------------------------------------------------------------------


def cell_text(cell: Tag) -> str:
    return "  ".join(part.text for part in blocks(cell)).replace("\n", "  ").replace("|", r"\|")


def table_grid(tag: Tag) -> list[list[str | None]]:
    """Lay the cells out by row and column, so that a cell under a row span keeps its own column; None is a place a span covers."""
    grid: list[list[str | None]] = []
    held: set[tuple[int, int]] = set()
    for y, row in enumerate(tag.find_all("tr")):
        cells: list[str | None] = []
        for cell in row.find_all(["td", "th"], recursive=False):
            while (y, len(cells)) in held:
                cells.append(None)
            across, down = int(str(cell.get("colspan") or 1)), int(str(cell.get("rowspan") or 1))
            held.update((y + dy, len(cells) + dx) for dy in range(1, down) for dx in range(across))
            cells.extend([cell_text(cell), *[None] * (across - 1)])
        while (y, len(cells)) in held:
            cells.append(None)
        grid.append(cells)
    return grid


def table_row(cells: list[str | None], width: int) -> str:
    padded = [*cells, *[None] * (width - len(cells))]
    return "|" + "".join(" |" if cell is None else f" {cell} |" for cell in padded)


def table(tag: Tag) -> list[Block]:
    grid = table_grid(tag)
    width = max((len(row) for row in grid), default=0)
    rows = [table_row(cells, width) for cells in grid]
    found = [Block("table", "\n".join([f"|{'  |' * width}", f"|{' --- |' * width}", *rows]))]
    number, title = tag.select_one("caption .tbl-number"), tag.select_one("caption .tbl-title")
    if number is not None:
        name = plain_title(number.get_text())
        caption = f"***{name}***" if title is None else f"***{name}*\n{tidy(title.get_text())}**"
        found.insert(0, Block("caption", caption))
    return found


# ---- pages -----------------------------------------------------------------------------------------


def parse(html: str) -> BeautifulSoup:
    return BeautifulSoup(html, "html.parser")


def required(root: Tag, selector: str, what: str) -> Tag:
    found = root.select_one(selector)
    if found is None:
        raise RefreshError(f"{what} not found ({selector}): the site's layout has changed")
    return found


def section_page(name: str, html: str, titles: dict[str, str]) -> Page:
    """Convert one chapter section; its "#" and first "##" lines come from the index, as the site's own menu names them."""
    source = required(parse(html), "main > article", name)
    chapter_title = numbered_title(required(source, "h1.chapter-title", name).extract().get_text())
    section_title = numbered_title(required(source, "h2.section-title", name).extract().get_text())
    chapter, section = (int(number) for number in re.findall(r"\d+", name))
    chapter_line = f"Chapter {chapter}: {titles[f'chap_{chapter}.html']}"
    title = f"# 7110.65 - {chapter_line}\n\n## Section {section}. {titles[name]}\n"
    if section == 1:
        title += f"\n# {chapter_title}\n"
    title += f"\n## {section_title}"
    body = join(blocks(source))
    return Page(str(local_name(name)), title, body, source, chapter_line, re.findall(r"(?m)^#### (.+)$", body))


def other_page(name: str, html: str) -> Page:
    """Convert an appendix or the Explanation of Changes."""
    source = required(parse(html), "main > article", name)
    page_title = numbered_title(required(source, "h1.title", name).extract().get_text())
    if repeated := source.select_one("h2.sectiontitle"):
        repeated.extract()
    appendix = re.match(r"Appendix [A-Z]", page_title)
    title = f"# 7110.65 - {appendix[0]}\n\n**{page_title}**" if appendix else f"# 7110.65 - {page_title}"
    return Page(str(local_name(name)), title, join(blocks(source)), source)


def glossary_entry(tag: Tag) -> list[Block]:
    """Convert a term and the start of its definition; a "-" ends the term the FAA marks as frequently used."""
    term = required(tag, "dfn", "glossary term").extract()
    name = plain_title(term.get_text().replace(EN_DASH, "-")) + ("-" if "frequently-used" in (term.get("class") or []) else "")
    definition = tidy(re.sub(rf"^\s*{EN_DASH}", "", inline(tag)))
    return [Block("heading", f"#### {name}"), *([Block("text", definition)] if definition else [])]


def glossary_block(tag: Tag) -> list[Block]:
    classes = tag.get("class") or []
    if "glossary-term-entry" in classes:
        return glossary_entry(tag)
    if "pcg-letter-heading" in classes:
        return [Block("heading", f"## {plain_title(tag.get_text())}")]
    return block(tag)


def simplify_glossary(article: Tag, soup: BeautifulSoup) -> None:
    """Make each cross-reference an italic paragraph of its own, and drop the links: every term is in the one file."""
    for hidden in article.select(".sr-only"):
        hidden.decompose()
    for link in article.select("a"):
        link.unwrap()
    for reference in article.select(".cross-ref"):
        reference.wrap(soup.new_tag("p")).append(reference.wrap(soup.new_tag("em")))


def glossary_page(letters: list[str]) -> Page:
    """Convert the glossary's letter pages into one file."""
    whole = parse("<article></article>")
    source = required(whole, "article", "glossary")
    found: list[Block] = []
    for html in letters:
        page = parse(html)
        article = required(page, "article.pcg-content", "glossary letter")
        source.append(parse(str(article)))
        simplify_glossary(article, page)
        for child in article.find_all(True, recursive=False):
            found.extend(glossary_block(child))
    title = (
        "# FAA Pilot/Controller Glossary (PCG)\n\n"
        f"Offline markdown reference for the FAA Pilot/Controller Glossary.\nSource: {SITE}{GLOSSARY}/\n\n---"
    )
    body = re.sub(rf"(?<=[A-Za-z]){EN_DASH}(?=[A-Za-z])", "-", join(found))
    return Page("pcg.md", title, body, source)


# ---- completeness ----------------------------------------------------------------------------------


def site_words(source: Tag) -> list[str]:
    """List the page's words in order, from its text and its list numbers alone, with a mark before each paragraph or term."""
    copy = parse(str(source))
    for hidden in copy.select(".sr-only"):
        hidden.decompose()
    for picture in copy.select("img.inline"):
        picture.replace_with(f" Image: {picture.get('alt') or picture.get('src')} ")
    for items in copy.select("ol"):
        for marker, item in zip(list_markers(items), items.find_all("li", recursive=False), strict=True):
            item.insert(0, f"{marker} ")
    for tag in copy.find_all([*BLOCK_TAGS, "br", "td", "th", "caption", "figcaption"]) + copy.select(".cross-ref, .fig-title, .tbl-title"):
        tag.insert_before(" ")
        tag.insert_after(" ")
    for tag in copy.select("h4, dfn, h1.pcg-letter-heading"):
        tag.insert_before(f" {START} ")
    return TOKEN.findall(copy.get_text())


def markdown_words(body: str) -> list[str]:
    return TOKEN.findall(HEADING.sub(f"{START} ", LINK.sub(r"\1", AUTOLINK.sub(r"\1", body)).replace("*", "")))


def split_paragraphs(words: list[str]) -> list[list[str]]:
    parts: list[list[str]] = [[]]
    for word in words:
        if word == START:
            parts.append([])
        else:
            parts[-1].append(word)
    return parts


def word_problems(page: Page) -> Iterator[str]:
    """Compare every paragraph or glossary term word by word and in order; no difference is allowed."""
    site, local = split_paragraphs(site_words(page.source)), split_paragraphs(markdown_words(page.body))
    for wanted, written in zip_longest(site, local, fillvalue=[]):
        if wanted != written:
            at = next((place for place, pair in enumerate(zip_longest(wanted, written)) if pair[0] != pair[1]), 0)
            near = slice(max(at - 6, 0), at + 12)
            yield f"{page.file_name}: {' '.join(wanted[:8])}: the site has '{' '.join(wanted[near])}', here '{' '.join(written[near])}'"


def heading_problems(page: Page) -> Iterator[str]:
    wanted = [numbered_title(tag.get_text()) for tag in page.source.select("h4")]
    if page.paragraphs != wanted:
        yield f"{page.file_name}: paragraph headings differ: {sorted(set(wanted) ^ set(page.paragraphs))}"
    numbers = Counter(match[1] for name in page.paragraphs if (match := HEADING_NUMBER.match(name)))
    yield from (f"{page.file_name}: {number} is a heading {count} times" for number, count in numbers.items() if count > 1)
    if page.chapter and numbers.total() != len(wanted):
        yield f"{page.file_name}: a paragraph heading has no number"
    last = [int(number.rsplit("-", 1)[1]) for number in numbers]
    if last != list(range(1, len(last) + 1)):
        yield f"{page.file_name}: paragraph numbers do not run from 1 without a gap: {last}"


def table_problems(page: Page) -> Iterator[str]:
    wanted = sum(len(tag.find_all("tr")) + 2 for tag in page.source.select("table"))
    found = len(re.findall(r"(?m)^ *\|", page.body))
    if wanted != found:
        yield f"{page.file_name}: {wanted} table lines expected, {found} written"


def figure_problems(page: Page) -> Iterator[str]:
    lines = {line.strip() for line in LIST_MARKER.sub("", page.body).split("\n")}
    for tag in page.source.select("figure"):
        parts = [tidy(inline(part)) for part in tag.select(".fig-number, .fig-title")]
        if missing := [part for part in parts if part not in lines]:
            yield f"{page.file_name}: figure text missing: {missing}"
    if len(page.source.select("img")) != len(page.source.select("figure img")) + page.body.count("[Image: "):
        yield f"{page.file_name}: an image outside a figure is not named"


def glossary_problems(page: Page) -> Iterator[str]:
    terms, headings = len(page.source.select("dfn")), page.body.count("#### ")
    if terms != headings:
        yield f"{page.file_name}: {terms} terms on the site, {headings} headings here"


def problems(pages: list[Page], glossary: Page) -> list[str]:
    found: list[str] = []
    for page in [*pages, glossary]:
        found.extend(word_problems(page))
        found.extend(table_problems(page))
        found.extend(figure_problems(page))
    for page in pages:
        found.extend(heading_problems(page))
    found.extend(glossary_problems(glossary))
    return found


def totals(pages: list[Page], glossary: Page) -> str:
    everything = [*pages, glossary]
    site, local = (
        sum(len(words) for words in side) for side in zip(*((site_words(p.source), markdown_words(p.body)) for p in everything), strict=True)
    )
    tables = sum(len(page.source.select("table")) for page in pages)
    rows = sum(len(page.source.select("tr")) for page in pages)
    return (
        f"{len(pages)} pages, {sum(len(page.paragraphs) for page in pages)} paragraphs, {tables} tables with {rows} rows, "
        f"{sum(len(page.source.select('figure')) for page in pages)} figures, {len(glossary.source.select('dfn'))} glossary terms; "
        f"{site} words on the site, {local} here"
    )


# ---- fetching --------------------------------------------------------------------------------------


def fetch(address: str) -> str:
    request = urllib.request.Request(f"{SITE}{address}", headers={"User-Agent": USER_AGENT})
    try:
        with urllib.request.urlopen(request, timeout=60) as response:
            return response.read().decode("utf-8")
    except (urllib.error.URLError, TimeoutError) as error:
        raise RefreshError(f"{SITE}{address}: {error}") from error


def open_cache(cache: Path, edition: Edition) -> None:
    """Record the edition an empty cache is about to hold, order and glossary alike; refuse a cache of any other."""
    record = cache / RECORD
    if not record.exists() and not any(cache.rglob("*.html")):
        cache.mkdir(parents=True, exist_ok=True)
        record.write_text(f"{edition.line()}\n", encoding="utf-8", newline="\n")
    held = record.read_text(encoding="utf-8").strip() if record.exists() else "pages of an unrecorded edition"
    if held != edition.line():
        raise RefreshError(f"the cache holds [{held}] and the site has [{edition.line()}]: empty the folder {cache}")


def cached(cache: Path, address: str) -> str:
    path = cache / address
    if not path.exists():
        time.sleep(PAUSE_SECONDS)
        html = fetch(address)
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(html, encoding="utf-8", newline="\n")
        print(f"fetched {address}")
    return path.read_text(encoding="utf-8")


def read_edition(index: str) -> Edition:
    soup = parse(index)
    order = re.search(r"7110\.65[A-Z]+", required(soup, "main h1", "the order's title").get_text())
    summary = required(soup, ".publication-summary", "the effective date").get_text(" ")
    effective, change = re.search(r"Effective:\s*(\d+/\d+/\d+)", summary), re.search(r"Change:\s*(Basic|(?:Change )?\d+)", summary)
    if order is None or effective is None or change is None:
        raise RefreshError(f"the index page does not name its edition: {summary}")
    day = datetime.strptime(effective[1], "%m/%d/%Y").date()  # noqa: DTZ007 -- a calendar date, no clock involved
    name = change[1] if not change[1].isdigit() else f"Change {change[1]}"
    return Edition(order[0], f"{day:%B} {day.day}, {day.year}", name)


def menu(index: str) -> dict[str, str]:
    """Map each page the index's menu names to its title, in the site's order."""
    links = parse(index).select("aside.navigation a.nav-link")
    return {str(link["href"]).removeprefix("./"): plain_title(link.get_text()) for link in links}


def order_page(cache: Path, name: str, edition: Edition) -> str:
    html = cached(cache, f"{ORDER}/{name}")
    if edition.order.removeprefix("7110.65") != required(parse(html), "a.publication_name", name).get_text(strip=True).removeprefix("7110.65"):
        raise RefreshError(f"{name} is not from {edition.order}: empty the cache folder {cache}")
    return html


def read_glossary(cache: Path) -> Page:
    names = sorted(set(re.findall(r'href="(glossary-[a-z]\.html)"', cached(cache, f"{GLOSSARY}/index.html"))))
    if not names:
        raise RefreshError("the glossary index names no letter page: the site's layout has changed")
    return glossary_page([cached(cache, f"{GLOSSARY}/{name}") for name in names])


def read_order(cache: Path, index: str, edition: Edition) -> list[Page]:
    titles = menu(index)
    wanted = [name for name in titles if local_name(name)]
    linked = {name for name in re.findall(r'href="(?:\./)?([a-z]\w+\.html)"', index) if local_name(name)}
    if not wanted or linked != set(wanted):
        raise RefreshError(f"the index's menu and its links differ: {sorted(linked ^ set(wanted))}")
    pages = []
    for name in wanted:
        html = order_page(cache, name, edition)
        sectional = name.startswith("chap") and name != "chap0_section_0.html"
        pages.append(section_page(name, html, titles) if sectional else other_page(name, html))
    return pages


# ---- output ----------------------------------------------------------------------------------------


def index_text(edition: Edition, pages: list[Page], glossary: Page) -> str:
    lines = ["# FAA Order JO 7110.65 - Air Traffic Control", "", edition.line(), "", "Offline markdown reference for 7110.65.", ""]
    lines += ["- [Explanation of Changes](explanation_of_changes.md)", "", "---"]
    chapter = ""
    for page in (page for page in pages if page.chapter):
        if page.chapter != chapter:
            lines += [*([""] if chapter else []), "", f"## {page.chapter}"]
            chapter = page.chapter
        section = re.findall(r"(?m)^## (.+)$", page.title)[0]
        lines += ["", f"### [{section}]({page.file_name})", "", *(f"- {name}" for name in page.paragraphs)]
    lines += ["", "## Appendices"]
    for page in (page for page in pages if page.file_name.startswith("appendix")):
        lines += ["", f"### [{page.title.split('\n')[0].removeprefix('# ')}]({page.file_name})", ""]
    letters = re.findall(r"(?m)^## (.)$", glossary.body)
    lines += ["## Pilot/Controller Glossary", "", "### [Pilot/Controller Glossary (PCG)](pcg.md)", ""]
    lines.append(
        f"Full FAA Pilot/Controller Glossary - {glossary.body.count('#### '):,} terms ({letters[0]}-{letters[-1]}) in one grep-friendly file. "
        'Search it for any ATC/pilot term definition (e.g. "MINIMUM VECTORING ALTITUDE").'
    )
    return "\n".join(lines) + "\n"


def write(out: Path, files: dict[str, str]) -> None:
    out.mkdir(parents=True, exist_ok=True)
    for name, text in files.items():
        (out / name).write_text(text, encoding="utf-8", newline="\n")
    for stale in sorted({path.name for path in out.glob("*.md")} - files.keys()):
        print(f"not in this edition, delete it: {out / stale}")


def refresh(out: Path, cache: Path) -> int:
    index = fetch(f"{ORDER}/index.html")
    edition = read_edition(index)
    open_cache(cache, edition)
    pages = read_order(cache, index, edition)
    glossary = read_glossary(cache)
    print(f"JO {edition.order} ({edition.change}), effective {edition.effective}: {totals(pages, glossary)}")
    if found := problems(pages, glossary):
        print("\n".join(["completeness check failed, nothing written:", *found]), file=sys.stderr)
        return EXIT_FAILED
    write(out, {page.file_name: page.text() for page in [*pages, glossary]} | {"INDEX.md": index_text(edition, pages, glossary)})
    print(f"completeness check passed, written to {out}")
    return 0


def check(out: Path) -> int:
    """Compare the live site, never the cache, with INDEX.md."""
    edition = read_edition(fetch(f"{ORDER}/index.html"))
    path = out / "INDEX.md"
    same = path.exists() and edition.line() in path.read_text(encoding="utf-8").split("\n")
    print(f"the site has JO {edition.order} ({edition.change}), effective {edition.effective}: {'up to date' if same else 'the local copy differs'}")
    return 0 if same else EXIT_NEWER


def main() -> int:
    parser = argparse.ArgumentParser(description="Refresh the local copy of FAA Order JO 7110.65 and the Pilot/Controller Glossary.")
    parser.add_argument("--out", type=Path, default=DEFAULT_OUT, help="folder of the Markdown files")
    parser.add_argument("--cache", type=Path, default=DEFAULT_CACHE, help="folder of the fetched pages; a page found there is not fetched again")
    parser.add_argument("--check", action="store_true", help="only compare the site's edition with INDEX.md: exit 0 when it is the same, 10 when not")
    arguments = parser.parse_args()
    try:
        return check(arguments.out) if arguments.check else refresh(arguments.out, arguments.cache)
    except RefreshError as error:
        print(f"error: {error}", file=sys.stderr)
        return EXIT_FAILED


if __name__ == "__main__":
    sys.exit(main())
