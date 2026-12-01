# Preparing author pages

`pagetext` prepares saved evidence for a model to read. It makes no network request,
starts no houseCARL, and interprets no author statement.

```
pagetext --mod 9001 --page 9001=full-page.json --out new-evidence-folder
pagetext --mod 9001 --catalog named-catalogue --with 9002 --out new-evidence-folder
```

A saved page is a full JSON provider archive with its original source date:
`modId`, `readDate` and/or `readAt`, and `data.mod` containing `modId`, `name`,
`description`, `modRequirements.nexusRequirements.nodes`, plus `data.modFiles`.
The unwrapped form with `mod` and `modFiles` at the root is also accepted. Rendered
MCP text, an HTML file, and a truncated description are not this archive format.
Use a provider's full saved response; this program does not fetch one.

`--page FILE` names the target page; repeat `--page ID=FILE` for named neighbours.
An explicitly named catalogue resolves only its current snapshot's exact raw origin,
checked by page identity and fetch instant. Local calendar dates are labels, not UTC
instants. The source archive and catalogue remain unchanged.

`pages.json` contains every requested page, including explicit unavailable entries,
the complete cleaned text and its UTF-8 SHA-256, raw archive identity and hash, source
date, URL, requirements, and numbered passages. `description-ID.txt` contains the
same text without a byte-order mark. Passage spans count Unicode code points;
their text concatenates to the cleaned text exactly once, including separators.
Passage ids are stable for unchanged text. A passage is a line/heading/list item
with its following line separators. There is no length limit and no recognized
advice vocabulary. Markup and media embeds are removed; prose is not summarized.

Optional `--instance DIR --profile NAME --game DIR` writes `profile-facts.json`.
Existing SkyWright readers supply enabled mod folders, Nexus ids, installed-file ids,
active plugins, source hashes and warnings. These are facts for a claim checker;
an unavailable profile never becomes an empty installed set. Output must use a new
or empty folder outside those read-only input trees.

Page preparation always records `readingStatus: not-read`. A saved page alone is
not author advice. The driving model's claims, quote verification and report belong
to the subsequent author-reading step.
