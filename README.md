# Folio

A modular, cross-platform document & design suite built in **C# (.NET 10)** and **Avalonia UI** — uniting **PDF**, **Sheets**, **Writer (`.docx`)**, **Slides (`.pptx`)**, **Design (`.fdesign`/`.svg` — Figma + draw.io hybrid)**, **Markdown**, **Photos**, **Archive (`.zip`/`.tar.gz`/`.fvault`)**, and **Diff (`.diff`/`.patch`/`.docx`/`.pdf`/`.xlsx`/images/hex/3-way)** inside one clean **single-file desktop application (`Folio.exe` + Windows Installer)** with **Side-by-Side Split View (`Ctrl+\`)**, **Universal Convert & Batch Hub**, **universal printing (`Ctrl+P`)**, **0 build warnings**, and **strictly permissive MIT / Apache 2.0 / BSD dependencies**.

![Folio Home](docs/images/welcome.png)

## Screenshots

| Design (Figma + draw.io Studio) | PDF |
| :---: | :---: |
| ![Design](docs/images/design-dark.png) | ![PDF](docs/images/pdf-editor-dark.png) |

| Sheets | Writer (`.docx`) |
| :---: | :---: |
| ![Sheets](docs/images/sheets-dark.png) | ![Writer](docs/images/writer-dark.png) |

| Slides (`.pptx`) | Markdown |
| :---: | :---: |
| ![Slides](docs/images/slides-dark.png) | ![Markdown](docs/images/docs-dark.png) |

| Photos | Archive (`.zip` / `.tar.gz` / `.fvault`) |
| :---: | :---: |
| ![Photos](docs/images/photos-dark.png) | ![Archive](docs/images/archive-dark.png) |

| Diff (Syntax + Myers + 3-Way + Visual + Hex) | |
| :---: | :---: |
| ![Diff](docs/images/diff-dark.png) | |

## What's Hard Under the Hood (v8.0 — Clean Single-File Packaging, Design Studio & Full Paid-Suite Parity)

* **Zero-Clutter Distribution & Suite Shell (`Folio.Core` / `Folio.UI` / `Folio.Desktop`):**
  * **Single-File Binary + Real Windows Installer:** Ships as a **Windows Inno Setup Installer (`Folio-Setup-x64.exe`)** with Start Menu shortcuts and file associations, a **1-file portable `Folio.exe`** (`Folio-Portable-win-x64.zip` — zero loose `.dll` files, self-extracting native `SkiaSharp` + `PDFium`), and a single-file Linux bundle (`folio-linux-x64.tar.gz` + `install.sh`).
  * **Side-by-Side Split View (`Ctrl+\`), Tab Power Controls & Persistent Settings (`Ctrl+,`):** Split any two open documents with a draggable `GridSplitter` and pane swap; right-click tabs to **Pin**, **Split Right**, **Close Others / Right**, **Copy Path**, or **Reveal in Explorer**; `Ctrl+Tab` / `Ctrl+1..9` / `Ctrl+Shift+T`.
  * **Universal Convert & Batch Hub + Live Jobs Bar + Fuzzy `Ctrl+K`:** Dedicated **Convert & Batch** section (`IConversionRegistry`) for offline cross-suite pipelines (single file or folder batch), subsequence Fuzzy + MRU `Ctrl+K`, Crash Recovery, External-Change Watch, User Templates, and universal `Ctrl+P` printing.
* **Design (`Folio.Design.Core` / `UI` — NEW 9th Module: Figma + draw.io Hybrid):**
  * **Infinite Pan/Zoom Vector & Diagram Canvas:** Dot/line grid, multi-page artboards, 14 native primitives (`Frame`, `Rectangle`, `Ellipse`, `Diamond`, `Cylinder`, `Parallelogram`, `Document`, `Cloud`, `Pill`, `StickyNote`, `Text`, `Path`, `Image`, `Connector`), 8-handle resize, magnetic smart snap guides, Layer Tree (visibility/lock/reorder), and Shape Library palette.
  * **Figma + draw.io Superpowers:** **Flex Auto-Layout** on Frames (Row/Column, padding, gap, alignment), **Smart Sticky Connectors** (4 magnetic anchor ports per node with Orthogonal, Curved Bézier, and Straight routing + labels + arrowheads), **Kahn Topological Auto-Arrange** (`Top-Down` / `Left-Right`), **Mermaid → Diagram Importer** (`flowchart TD/LR`), **Dev Mode CSS Inspector**, `.fdesign` JSON + **SVG Export/Import** + 2× Retina `SkiaSharp` PNG + multi-artboard PDF export.
* **PDF (`Folio.Pdf.Core` / `UI`):**
  * **Priority-Queued `PDFium` Render Scheduler & Acrobat-Class Studio:** Dedicated worker thread with `PriorityQueue` (`VisibleViewport` > `AdjacentPrefetch` > `Thumbnail`), 192 MB LRU cache, I-Beam Text Selection, Measure Ruler (`mm · in · pt`), E-Signature Studio, Visual CropBox, Whiteout, 2-Up Facing Pages, Night Mode, and 240-DPI verified Burn-In Redaction.
  * **v8.0 Compliance & Forms Suite:** **Preflight Inspector** (page geometry, metadata/privacy leak audit, form field count), **1-Click PII Auto-Redaction Presets** (Emails, Phones, SSNs/IDs, Credit Cards, IPv4, ISO Dates), **Interactive AcroForm Field Creator** (Text & CheckBox `/Widget` fields), **SHA-256 Integrity Seal Certificate Export**, Privacy Sanitize Copy, Bates numbering, Custom Headers/Footers, PDF → Word (`.docx`), and Batch Pipelines.
* **Sheets (`Folio.Sheets.Core` / `UI`):**
  * **65+ Excel-Compatible Formula Engine & Incremental DAG:** Hand-written lexer, recursive-descent parser, cross-sheet refs, Kahn DAG recalc, `XLOOKUP`, `SUMIFS`, `COUNTIFS`, `AVERAGEIFS`, `UNIQUE`, `FILTER`, statistical & date math, `1000×52` grid, drag-AutoFill, Flash Fill (`Ctrl+E`), ETL Cleaner, AutoFilter, Freeze Panes, Pivot Summaries, Conditional Formatting, Live Charts, and styled PDF export.
  * **v8.0 Modeling & Auditing:** **Named Ranges** (live formula expansion + `.xlsx` `DefinedNames` round-trip), **Goal Seek** (secant/Newton What-If solver), **Formula Auditing** (`Trace Precedents / Dependents` DAG traversal), **Cell Notes** (`.xlsx` comment round-trip), and **Format as Table** (banded rows, header styling, automatic `Total` row).
* **Writer (`Folio.Writer.Core` / `UI`):**
  * **Full Word-Class Authoring & OOXML Round-Trip:** Inline rich runs, 5-color Highlight, Sup/Sub, Justify, 3-level lists, Page Setup (`A4`/`Letter`/`Legal`), OOXML Track Changes (`<w:ins>`/`<w:del>`), Review Comments, `FootnotesPart`, Hyperlinks, embedded images, Mail Merge (`.csv`/`.xlsx`), and `.docx ↔ .md`.
  * **v8.0 Publishing & Review Tools:** **2-Column Newsletter Layout** & diagonal **Page Watermarks** in PDF export, **Table Formulas** (`=SUM(ABOVE)`, `=AVERAGE(ABOVE)`, `=SUM(LEFT)`, `=MIN`, `=MAX`, `=COUNT`), **Outline Section Reordering (`↑`/`↓`)**, **Readability & Repeated-Word Analyzer** (Flesch Reading Ease), **Citations & Bibliography**, and **Review-Lock Protection**.
* **Slides (`Folio.Slides.Core` / `UI`):**
  * **Design Studio, SmartArt & Morph:** 6 layouts, native `<a:tbl>` tables, shapes, native **Bar Charts**, 8-handle resize + rotation, multi-select Align/Distribute, **1-Click `MD → Deck`**, **SmartArt Diagram Presets** (`Process`, `Timeline`, `Funnel`, `OrgChart`), **Slide Master** global font/accent/footer application, **Morph Transition** geometry interpolation, and `F5` Fullscreen Presenter (Laser Pointer `L`, Pen `P`, `B`/`W`, Notes HUD).
* **Markdown (`Folio.Docs.Core` / `UI`):**
  * **Obsidian/Typora-Class Workspace:** YAML Frontmatter cards, Callouts, Footnotes, `[[wikilinks]]`, GFM tables, interactive checkboxes, synced `Editor | Split | Preview`, Line Numbers, Focus Mode, **Typewriter Scrolling**, **Word-Goal Progress Tracker**, **Incoming Backlinks Panel**, **Interactive Force-Directed Vault Knowledge Graph** (click any node to open!), HTML5 / PDF / **`.md → .docx`** export.
* **Photos (`Folio.Photos.Core` / `UI`):**
  * **Lightroom + Snagit Studio:** Exposure, Highlights, Shadows, Tint, 3-point Levels LUT, **5-Point Tone Curve**, **Clarity / Dehaze**, **Split Toning**, **8-Channel HSL Color Mixer**, Straighten (`-45°..+45°`), 8-handle Crop, Privacy Censor, Before/After Compare, **Screenshot Markup Layer** (`Arrow`, `Rect`, `Step ①②③`, `Text`, `Watermark`), **1-Click Screen Capture**, **Edit Recipes (`.fpreset` Copy/Paste/Save)**, Folder Filmstrip, and PDF Contact Sheets.
* **Archive (`Folio.Archive.Core` / `UI`):**
  * **Full 7-Zip/WinRAR + Encrypted Vault:** Multi-select Extract/Delete, column sorting, drag-drop add, SHA-256/CRC32 inspector, `.zip ↔ .tar ↔ .tar.gz`, **Transparent Edit-in-Place & Auto-Repack**, **AES-256-GCM Encrypted Vault (`.fvault`, PBKDF2-SHA256 — encrypts filenames + content)**, **Multi-Volume Split (`.001`) & Rejoin**, **ZIP Archive Comments**, and **SHA-256 Duplicate File Finder**.
* **Diff (`Folio.Diff.Core` / `UI`):**
  * **Beyond Compare Parity + Visual & Hex Diff:** Myers `O(ND)` diff with inline word highlights + **live Syntax Highlighting**, per-hunk `→`/`←` merge arrows, **3-Way Merge Studio**, **Visual Image Diff Heatmap**, **Spreadsheet Cell & Formula Diff**, **Binary Hex Byte-Level Diff**, **Rules-Based Ignore Filters** (`Ignore Blank Lines` + `Ignore Regex Pattern`), Recursive Folder Diff & Sync, **Standalone HTML5 Diff Report**, `.patch`, and **PDF Redline Report**.

## Architecture

Every module is split into a UI-agnostic `*.Core` engine and a thin `*.UI` Avalonia module. Sibling modules never reference each other directly — they register against `Folio.Core` abstractions (`IDocumentModule`, `IDocumentSession`, `ICommandHistory`, `IDocumentConverter`, `IUserSettingsService`, `IPrintService`) and are composed via DI in `Folio.Desktop`. See [docs/architecture.md](docs/architecture.md) for the dependency graph and ADR trade-off notes.

```text
Folio/
├── .github/workflows/          # ci.yml (Windows + Ubuntu single-file xvfb-run) & release.yml
├── installer/                  # FolioSetup.iss (Inno Setup 6) + linux-install.sh
├── docs/                       # architecture.md + screenshots
├── src/
│   ├── Folio.Core/             # UI-agnostic contracts, undo/redo, settings, recents, registries
│   ├── Folio.UI/               # Shared Avalonia chrome, Split View, Convert Hub, themes, Fuzzy Ctrl+K
│   ├── Folio.Desktop/          # Single-file Folio.exe entry point, DI root, MainWindow, PrintService
│   └── Modules/
│       ├── Pdf/                # Folio.Pdf.Core + Folio.Pdf.UI
│       ├── Sheets/             # Folio.Sheets.Core + Folio.Sheets.UI
│       ├── Writer/             # Folio.Writer.Core + Folio.Writer.UI
│       ├── Slides/             # Folio.Slides.Core + Folio.Slides.UI
│       ├── Design/             # Folio.Design.Core + Folio.Design.UI (Figma + draw.io studio)
│       ├── Docs/               # Folio.Docs.Core + Folio.Docs.UI
│       ├── Photos/             # Folio.Photos.Core + Folio.Photos.UI
│       ├── Archive/            # Folio.Archive.Core + Folio.Archive.UI
│       └── Diff/               # Folio.Diff.Core + Folio.Diff.UI
└── tests/                      # 162 automated xUnit tests across 11 test assemblies (31 projects total)
```

## Download

Pre-built, self-contained releases (no .NET runtime install required) are published automatically on [GitHub Releases](https://github.com/StefanSchutte/Folio/releases):
* **Windows Installer (Recommended):** `Folio-Setup-x64.exe` — installs Folio with Start Menu shortcut & file associations.
* **Windows Portable (Single File):** `Folio-Portable-win-x64.zip` — contains **only `Folio.exe`** (zero loose DLLs!).
* **Linux (`x64`):** `folio-linux-x64.tar.gz` — single-file `Folio` binary + `install.sh` desktop launcher.

## Getting Started

Requires **.NET 10 SDK** (to build from source).

```bash
dotnet test
dotnet run --project src/Folio.Desktop
```

Optional CLI flags: `dotnet run --project src/Folio.Desktop -- --theme light --convert --sample-design --sample-sheet --sample-writer --sample-slides --sample-doc --sample-photo --sample-archive --sample-diff` or pass any supported file path.
