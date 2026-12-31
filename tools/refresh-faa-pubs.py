# /// script
# requires-python = ">=3.13"
# dependencies = ["beautifulsoup4>=4.12"]
# ///
"""Refresh the local Markdown copy of FAA Order JO 7110.65 with the Pilot/Controller Glossary, or of the AIM.

Reads the edition the FAA publishes as HTML, converts every section, the appendices, the Explanation of
Changes and the order's glossary, checks that nothing was lost, and only then writes the files. A failed
check writes nothing and exits 1.

    uv run tools/refresh-faa-pubs.py 7110                 # fetch what the cache lacks, convert, check, write
    uv run tools/refresh-faa-pubs.py aim                  # the same for the Aeronautical Information Manual
    uv run tools/refresh-faa-pubs.py aim --check          # is the site's edition the one INDEX.md names? 0 yes, 10 no
    uv run tools/refresh-faa-pubs.py aim --cache <dir>    # keep the fetched pages somewhere else

Only the index is read from the site on every run. The cache records the edition its pages came from, and
a cache of another edition or change is refused until its folder is emptied.
"""

from __future__ import annotations

import argparse
import http.client
import re
import sys
import time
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
GLOSSARY = "pcg_html"
USER_AGENT = "docs-refresh/1.0"
PAUSE_SECONDS = 1.0
REPO = Path(__file__).resolve().parents[1]
DEFAULT_OUT = REPO / ".claude" / "reference" / "faa"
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
# The marks a line starts with: the indent and bullet of list items, and the ">" of the boxes it stands in.
LINE_PREFIX = re.compile(r"^(?:[ ]|- |>(?: |$))*", re.MULTILINE)
QUOTE = re.compile(r"^(?:[ ]|>(?: |$))+", re.MULTILINE)
LIST_MARKER = re.compile(r"^(?:[ ]|> )*- \S+ ", re.MULTILINE)
# One level of a line's start: an item's indent, a box's quote mark or an item's bullet.
LINE_UNIT = re.compile(r"(?P<indent>  )|(?P<quote>>(?: |$))|(?P<bullet>- )")
ITEM_MARKER = re.compile(r"(?:(?:\d+|[a-z]+)\.|\((?:\d+|[a-z]+)\)|\[(?:\d+|[a-z]+)\])(?!\S)")
LINK = re.compile(r"\[((?:[^\[\]]|\[[^\]]*\])*)\]\([^)\s]*\)")
AUTOLINK = re.compile(r"<(https?://[^>\s]*)>")
HEADING = re.compile(r"^#{2,4} ", re.MULTILINE)
START = "\u00b6"
# A number keeps its decimal point, so that "1.5" is not "1 5".
TOKEN = re.compile(rf"{START}|[^\W_]+(?:(?<=\d)\.(?=\d)[^\W_]+)*|[^\w\s{DASHES}*|\\\[\]().,:;'\"\u2018\u2019\u201c\u201d#-]")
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
class Publication:
    """What differs from one publication to the other."""

    site_folder: str
    out_folder: str
    short_name: str
    title: str
    # The edition's name in the index page's title.
    edition_name: re.Pattern[str]
    # What each page's header calls the publication, where that is not the edition's name.
    page_label: str | None
    has_glossary: bool
    # What the index file says it leaves out, where the FAA's own index does not name a page.
    not_included: str | None

    def address(self) -> str:
        return f"{SITE}{self.site_folder}/"


PUBLICATIONS = {
    "7110": Publication(
        site_folder="atc_html",
        out_folder="7110.65",
        short_name="7110.65",
        title="FAA Order JO 7110.65 - Air Traffic Control",
        edition_name=re.compile(r"JO 7110\.65[A-Z]+"),
        page_label=None,
        has_glossary=True,
        not_included=None,
    ),
    "aim": Publication(
        site_folder="aim_html",
        out_folder="aim",
        short_name="AIM",
        title="Aeronautical Information Manual (AIM)",
        edition_name=re.compile("Aeronautical Information Manual"),
        page_label="AIM",
        has_glossary=False,
        not_included=(
            "Not included: [Code of Federal Regulations and Advisory Circulars]"
            f"({SITE}aim_html/chap0_cfr.html), a list of links the FAA's own index does not name."
        ),
    ),
}


@dataclass(frozen=True)
class Edition:
    name: str
    effective: str
    change: str
    source: str

    def summary(self) -> str:
        return f"{self.name} ({self.change}), effective {self.effective}"

    def line(self) -> str:
        return f"Edition: {self.summary()}. Source: {self.source}"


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


def local_target(href: str, address: str) -> str:
    """Point a link at the local file of the page it names; any link out of the publication at this address stays on the web."""
    url = urlsplit(urljoin(address, href))
    if not url.path.startswith(urlsplit(address).path):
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
    if match := re.fullmatch(r"(appendix_[a-z\d])\.html", page):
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


def shows_its_address(link: Tag) -> bool:
    return link.get_text(strip=True) == link.get("href")


def prepare(source: Tag, publication: Publication) -> None:
    """Point the page's links at the files they will have here, and keep a raised number off the number before it: "1 1/2", not "11/2"."""
    for raised in source.select("sup"):
        before = raised.previous_sibling
        if before is not None and before.get_text()[-1:].isdigit() and raised.get_text().lstrip()[:1].isdigit():
            raised.insert_before(" ")
    for link in source.select("a[href]"):
        if link["href"] and not shows_its_address(link):
            link["href"] = local_target(str(link["href"]), publication.address())


def inline_link(tag: Tag, inner: str) -> str:
    href, label = str(tag.get("href") or ""), inner.strip()
    if not href or not label:
        return inner
    return f"<{href}>" if shows_its_address(tag) else f"[{label}]({href})"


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


def is_box(tag: Tag) -> bool:
    return tag.name == "aside" and tag.select_one(".block-title") is not None and tag.select_one(".block-content") is not None


def quoted(text: str) -> str:
    return "\n".join(f"> {line}" if line else ">" for line in text.split("\n"))


def box(tag: Tag) -> list[Block]:
    """Convert a NOTE, EXAMPLE, PHRASEOLOGY, REFERENCE or INTERPRETATION box to a block quote."""
    if not is_box(tag):
        return blocks(tag)
    title, content = required(tag, ".block-title", "box title"), required(tag, ".block-content", "box content")
    text = f"{plain_title(title.get_text())}\n\n{join(blocks(content))}"
    # A table cell is one line, which no block quote can stand in.
    return [Block("box", text if tag.find_parent("table") else quoted(text))]


def named_pictures(source: Tag) -> list[Tag]:
    """List the pictures written as "[Image: ...]": all but the one a numbered figure shows, which its caption names."""
    return [
        picture
        for picture in source.select("img")
        if "inline" in (picture.get("class") or []) or (holder := picture.find_parent("figure")) is None or not holder.select_one(".fig-number")
    ]


def figure(tag: Tag) -> list[Block]:
    """Convert a figure to its caption and the tables it holds; one with neither caption nor text is named by its picture."""
    number, title = tag.select_one(".fig-number"), tag.select_one(".fig-title")
    if number is None:
        if tag.get_text(strip=True) or not tag.select_one("img"):
            raise RefreshError(f"a figure has no FIG number: {tag.get_text(' ', strip=True)[:80]}")
        return [Block("figure", tidy(inline(tag)))]
    caption = [tidy(inline(part)) for part in (number, title) if part is not None]
    held = [part for child in tag.find_all(True, recursive=False) if child.name == "table" or child.find("table") for part in block(child)]
    return [Block("figure", "\n".join(caption)), *held]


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
    """Number a list as the FAA's style sheet does: by the class of the list, whatever its depth or its type attribute.

    The items of a list with authored markers have theirs in their text. The style sheet numbers every other list
    inside a box 1, 2, 3, whatever its class, so that a number cited from here is the one the FAA's page shows.
    """
    if tag.has_attr("start") or any(item.has_attr("value") for item in tag.find_all("li", recursive=False)):
        raise RefreshError(f"a list has a start or value attribute, which this converter does not count: {tag.get_text(' ', strip=True)[:80]}")
    classes = [str(name) for name in tag.get("class") or []]
    items = tag.find_all("li", recursive=False)
    if "authored-marker" in classes and all(item.select_one(".li-number") for item in items):
        return [""] * len(items)
    if tag.find_parent("aside"):
        return [f"{number}." for number in range(1, len(items) + 1)]
    form = next((LEVEL_MARKERS[name] for name in classes if name in LEVEL_MARKERS), None)
    if form is None and "glossary-sub-list" in classes:
        form = f"{tag.get('type')}."
    if form is None or not {"a", "1"} & set(form):
        raise RefreshError(f"a list has no level this converter knows: {classes}: {tag.get_text(' ', strip=True)[:80]}")
    return [form.replace("1", str(number)) if "1" in form else form.replace("a", letter(number)) for number in range(1, len(items) + 1)]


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


def article(name: str, html: str, publication: Publication) -> Tag:
    source = required(parse(html), "main > article", name)
    prepare(source, publication)
    return source


def section_page(name: str, html: str, titles: dict[str, str], publication: Publication) -> Page:
    """Convert one chapter section; its "#" and first "##" lines come from the index, as the site's own menu names them."""
    source = article(name, html, publication)
    chapter_title = numbered_title(required(source, "h1.chapter-title", name).extract().get_text())
    section_title = numbered_title(required(source, "h2.section-title", name).extract().get_text())
    chapter, section = (int(number) for number in re.findall(r"\d+", name))
    chapter_line = f"Chapter {chapter}: {titles[f'chap_{chapter}.html']}"
    title = f"# {publication.short_name} - {chapter_line}\n\n## Section {section}. {titles[name]}\n"
    if section == 1:
        title += f"\n# {chapter_title}\n"
    title += f"\n## {section_title}"
    body = join(blocks(source))
    return Page(str(local_name(name)), title, body, source, chapter_line, re.findall(r"(?m)^#### (.+)$", body))


def other_page(name: str, html: str, publication: Publication) -> Page:
    """Convert an appendix or the Explanation of Changes."""
    source = article(name, html, publication)
    page_title = numbered_title(required(source, "h1.title", name).extract().get_text())
    if repeated := source.select_one("h2.sectiontitle"):
        repeated.extract()
    body = join(blocks(source))
    title = f"# {publication.short_name} - {page_title}"
    if match := re.fullmatch(r"appendix_([a-z\d])\.html", name):
        appendix = f"Appendix {match[1].upper()}"
        title = f"# {publication.short_name} - {appendix}"
        if body.split("\n")[0] != f"**{appendix}. {page_title}**":
            title += f"\n\n**{page_title}**"
    return Page(str(local_name(name)), title, body, source)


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
    for picture in named_pictures(copy):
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
    text = LINE_PREFIX.sub("", body)
    return TOKEN.findall(HEADING.sub(f"{START} ", LINK.sub(r"\1", AUTOLINK.sub(r"\1", text)).replace("*", "")))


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
    found = len(re.findall(r"(?m)^(?:[ ]|> )*\|", page.body))
    if wanted != found:
        yield f"{page.file_name}: {wanted} table lines expected, {found} written"


def figure_problems(page: Page) -> Iterator[str]:
    lines = {line.strip() for line in QUOTE.sub("", LIST_MARKER.sub("", page.body)).split("\n")}
    for tag in page.source.select("figure"):
        parts = [tidy(inline(part)) for part in tag.select(".fig-number, .fig-title")]
        if missing := [part for part in parts if part not in lines]:
            yield f"{page.file_name}: figure text missing: {missing}"
    if len(named_pictures(page.source)) != page.body.count("[Image: "):
        yield f"{page.file_name}: a picture no caption names is not named"


@dataclass(frozen=True)
class Placed:
    """A list item or a box where it stands: the prefix of its line, then its marker or title."""

    kind: str
    prefix: str
    label: str
    # The words that follow, for the report only.
    words: str = field(compare=False)


def site_prefix(tag: Tag) -> str:
    levels = ["  " if parent.name == "li" else "> " for parent in tag.parents if parent.name == "li" or is_box(parent)]
    return "".join(reversed(levels))


def site_item(item: Tag) -> Placed:
    parent = required_parent(item)
    items = parent.find_all("li", recursive=False)
    marker = list_markers(parent)[next(at for at, other in enumerate(items) if other is item)] if parent.name == "ol" else ""
    words = item.get_text(" ").split()[:8]
    # A bulleted item, or one whose marker is in its text, reads it from there, as the written line does.
    found = ITEM_MARKER.match(marker or item.get_text().lstrip())
    return Placed("item", site_prefix(item), found[0] if found else "", " ".join(words))


def required_parent(tag: Tag) -> Tag:
    if tag.parent is None:
        raise RefreshError(f"a list item stands in no list: {tag.get_text(' ', strip=True)[:80]}")
    return tag.parent


def site_structure(source: Tag) -> Iterator[Placed]:
    """List the items and boxes of a page in document order, all but those in a table, whose cell is one line."""
    for tag in source.find_all(["li", "aside"]):
        if tag.find_parent("table"):
            continue
        if tag.name == "li":
            yield site_item(tag)
        elif is_box(tag):
            title = required(tag, ".block-title", "box title").get_text()
            yield Placed("box", site_prefix(tag), plain_title(title), " ".join(tag.get_text(" ").split()[:8]))


def written_line(line: str, depth: int) -> tuple[list[Placed], int]:
    """Read the items a line starts, and the box it opens when it stands deeper in quotes than the line before."""
    found: list[Placed] = []
    prefix, outside, quotes, at = "", "", 0, 0
    while unit := LINE_UNIT.match(line, at):
        at = unit.end()
        if unit["quote"] is not None:
            quotes, outside, prefix = quotes + 1, prefix, f"{prefix}> "
            continue
        if unit["bullet"] is not None:
            marker = ITEM_MARKER.match(line[at:].replace("*", ""))
            found.append(Placed("item", prefix, marker[0] if marker else "", line[at : at + 60]))
        prefix += "  "
    if quotes > depth:
        found.append(Placed("box", outside, line[at:], line[at : at + 60]))
    return found, quotes


def written_structure(body: str) -> Iterator[Placed]:
    depth = 0
    for line in body.split("\n"):
        found, depth = written_line(line, depth)
        yield from found


def structure_problems(page: Page) -> Iterator[str]:
    """Compare the depth and marker of every item and the title and depth of every box; report a page's first difference."""
    for wanted, written in zip_longest(site_structure(page.source), written_structure(page.body)):
        if wanted != written:
            yield f"{page.file_name}: structure differs: the site has {wanted}, here {written}"
            return


def glossary_problems(page: Page) -> Iterator[str]:
    terms, headings = len(page.source.select("dfn")), page.body.count("#### ")
    if terms != headings:
        yield f"{page.file_name}: {terms} terms on the site, {headings} headings here"


def problems(pages: list[Page], glossary: Page | None) -> list[str]:
    found: list[str] = []
    for page in with_glossary(pages, glossary):
        found.extend(word_problems(page))
        found.extend(table_problems(page))
        found.extend(figure_problems(page))
        found.extend(structure_problems(page))
    for page in pages:
        found.extend(heading_problems(page))
    if glossary is not None:
        found.extend(glossary_problems(glossary))
    return found


def with_glossary(pages: list[Page], glossary: Page | None) -> list[Page]:
    return pages if glossary is None else [*pages, glossary]


def totals(pages: list[Page], glossary: Page | None) -> str:
    everything = with_glossary(pages, glossary)
    site, local = (
        sum(len(words) for words in side) for side in zip(*((site_words(p.source), markdown_words(p.body)) for p in everything), strict=True)
    )
    tables = sum(len(page.source.select("table")) for page in pages)
    rows = sum(len(page.source.select("tr")) for page in pages)
    terms = "" if glossary is None else f", {len(glossary.source.select('dfn'))} glossary terms"
    return (
        f"{len(pages)} pages, {sum(len(page.paragraphs) for page in pages)} paragraphs, {tables} tables with {rows} rows, "
        f"{sum(len(page.source.select('figure')) for page in pages)} figures{terms}; "
        f"{site} words on the site, {local} here"
    )


# ---- fetching --------------------------------------------------------------------------------------


def fetch(address: str) -> str:
    request = urllib.request.Request(f"{SITE}{address}", headers={"User-Agent": USER_AGENT})
    try:
        with urllib.request.urlopen(request, timeout=60) as response:
            return response.read().decode("utf-8")
    except (http.client.HTTPException, OSError) as error:
        raise RefreshError(f"{SITE}{address}: {error!r}") from error


def require_whole(html: str, refusal: str) -> None:
    """Refuse a page a dropped connection or a killed run cut short."""
    if not html.rstrip().endswith("</html>"):
        raise RefreshError(refusal)


def fetch_index(publication: Publication) -> str:
    address = f"{publication.site_folder}/index.html"
    html = fetch(address)
    require_whole(html, f"{SITE}{address} does not end in </html>: run it again")
    return html


def open_cache(cache: Path, edition: Edition) -> None:
    """Record the edition an empty cache is about to hold, the order's glossary included; refuse a cache of any other."""
    record = cache / RECORD
    if not record.exists() and not any(cache.rglob("*.html")):
        cache.mkdir(parents=True, exist_ok=True)
        record.write_text(f"{edition.line()}\n", encoding="utf-8", newline="\n")
    held = record.read_text(encoding="utf-8").strip() if record.exists() else "pages of an unrecorded edition"
    if held != edition.line():
        raise RefreshError(f"the cache holds [{held}] and the site has [{edition.line()}]: empty the folder {cache}")


def cached(cache: Path, address: str) -> str:
    path = cache / address
    refusal = f"{path} does not end in </html>: delete it and run again"
    if not path.exists():
        time.sleep(PAUSE_SECONDS)
        html = fetch(address)
        require_whole(html, refusal)
        path.parent.mkdir(parents=True, exist_ok=True)
        part = path.with_name(f"{path.name}.part")
        part.write_text(html, encoding="utf-8", newline="\n")
        part.replace(path)
        print(f"fetched {address}")
    html = path.read_text(encoding="utf-8")
    require_whole(html, refusal)
    return html


def read_edition(index: str, publication: Publication) -> Edition:
    soup = parse(index)
    name = publication.edition_name.search(plain_title(required(soup, "main h1", "the publication's title").get_text()))
    summary = required(soup, ".publication-summary", "the effective date").get_text(" ")
    effective, change = re.search(r"Effective:\s*(\d+/\d+/\d+)", summary), re.search(r"Change:\s*(Basic|(?:Change )?\d+)", summary)
    if name is None or effective is None or change is None:
        raise RefreshError(f"the index page does not name its edition: {summary}")
    day = datetime.strptime(effective[1], "%m/%d/%Y").date()  # noqa: DTZ007 -- a calendar date, no clock involved
    change_name = change[1] if not change[1].isdigit() else f"Change {change[1]}"
    return Edition(name[0], f"{day:%B} {day.day}, {day.year}", change_name, publication.address())


def menu(index: str) -> dict[str, str]:
    """Map each page the index's menu names to its title, in the site's order."""
    links = parse(index).select("aside.navigation a.nav-link")
    return {str(link["href"]).removeprefix("./"): plain_title(link.get_text()) for link in links}


def publication_page(cache: Path, name: str, edition: Edition, publication: Publication) -> str:
    html = cached(cache, f"{publication.site_folder}/{name}")
    label = required(parse(html), "a.publication_name", name).get_text(strip=True)
    if not label or not (publication.page_label or edition.name).endswith(label):
        raise RefreshError(f"{name} is not from {edition.name}: empty the cache folder {cache}")
    return html


def read_glossary(cache: Path) -> Page:
    names = sorted(set(re.findall(r'href="(glossary-[a-z]\.html)"', cached(cache, f"{GLOSSARY}/index.html"))))
    if not names:
        raise RefreshError("the glossary index names no letter page: the site's layout has changed")
    return glossary_page([cached(cache, f"{GLOSSARY}/{name}") for name in names])


def read_pages(cache: Path, index: str, edition: Edition, publication: Publication) -> list[Page]:
    titles = menu(index)
    wanted = [name for name in titles if local_name(name)]
    linked = {name for name in re.findall(r'href="(?:\./)?([a-z]\w+\.html)"', index) if local_name(name)}
    if not wanted or linked != set(wanted):
        raise RefreshError(f"the index's menu and its links differ: {sorted(linked ^ set(wanted))}")
    pages = []
    for name in wanted:
        html = publication_page(cache, name, edition, publication)
        sectional = name.startswith("chap") and name != "chap0_section_0.html"
        pages.append(section_page(name, html, titles, publication) if sectional else other_page(name, html, publication))
    return pages


# ---- output ----------------------------------------------------------------------------------------


def index_text(publication: Publication, edition: Edition, pages: list[Page], glossary: Page | None) -> str:
    lines = [f"# {publication.title}", "", edition.line(), ""]
    if publication.not_included:
        lines += [publication.not_included, ""]
    lines += [f"Offline markdown reference for {publication.short_name}.", ""]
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
    if glossary is not None:
        lines += glossary_index(glossary)
    return "\n".join(lines).rstrip("\n") + "\n"


def glossary_index(glossary: Page) -> list[str]:
    letters = re.findall(r"(?m)^## (.)$", glossary.body)
    return [
        "## Pilot/Controller Glossary",
        "",
        "### [Pilot/Controller Glossary (PCG)](pcg.md)",
        "",
        (
            f"Full FAA Pilot/Controller Glossary - {glossary.body.count('#### '):,} terms ({letters[0]}-{letters[-1]}) in one grep-friendly file. "
            'Search it for any ATC/pilot term definition (e.g. "MINIMUM VECTORING ALTITUDE").'
        ),
    ]


def write(out: Path, files: dict[str, str]) -> None:
    out.mkdir(parents=True, exist_ok=True)
    for name, text in files.items():
        (out / name).write_text(text, encoding="utf-8", newline="\n")
    for stale in sorted({path.name for path in out.glob("*.md")} - files.keys()):
        print(f"not in this edition, delete it: {out / stale}")


def refresh(publication: Publication, out: Path, cache: Path) -> int:
    index = fetch_index(publication)
    edition = read_edition(index, publication)
    open_cache(cache, edition)
    pages = read_pages(cache, index, edition, publication)
    glossary = read_glossary(cache) if publication.has_glossary else None
    print(f"{edition.summary()}: {totals(pages, glossary)}")
    if found := problems(pages, glossary):
        print("\n".join(["completeness check failed, nothing written:", *found]), file=sys.stderr)
        return EXIT_FAILED
    files = {page.file_name: page.text() for page in with_glossary(pages, glossary)}
    write(out, files | {"INDEX.md": index_text(publication, edition, pages, glossary)})
    print(f"completeness check passed, written to {out}")
    return 0


def check(publication: Publication, out: Path) -> int:
    """Compare the live site, never the cache, with INDEX.md."""
    edition = read_edition(fetch_index(publication), publication)
    path = out / "INDEX.md"
    same = path.exists() and edition.line() in path.read_text(encoding="utf-8").split("\n")
    print(f"the site has {edition.summary()}: {'up to date' if same else 'the local copy differs'}")
    return 0 if same else EXIT_NEWER


def main() -> int:
    parser = argparse.ArgumentParser(description="Refresh the local copy of FAA Order JO 7110.65 with its glossary, or of the AIM.")
    parser.add_argument("publication", choices=PUBLICATIONS, help="which publication to refresh")
    parser.add_argument("--out", type=Path, help="folder of the Markdown files (default: the publication's own under .claude/reference/faa)")
    parser.add_argument(
        "--cache", type=Path, help="folder of the fetched pages; a page found there is not fetched again (default: .tmp/faa/<publication>)"
    )
    parser.add_argument("--check", action="store_true", help="only compare the site's edition with INDEX.md: exit 0 when it is the same, 10 when not")
    arguments = parser.parse_args()
    publication = PUBLICATIONS[arguments.publication]
    out = arguments.out or DEFAULT_OUT / publication.out_folder
    try:
        return check(publication, out) if arguments.check else refresh(publication, out, arguments.cache or DEFAULT_CACHE / arguments.publication)
    except RefreshError as error:
        print(f"error: {error}", file=sys.stderr)
        return EXIT_FAILED


if __name__ == "__main__":
    sys.exit(main())
