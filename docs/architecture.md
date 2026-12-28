# Folio Architecture & Design Decisions

## High-Level Module Graph

Every suite module is split into a **UI-agnostic `*.Core` engine** and a **thin `*.UI` Avalonia module**. Sibling modules never reference each other directly — cross-suite workflows (such as exporting a `.xlsx` workbook or `.docx` proposal to PDF and opening it in PDF Studio, or printing any active tab via `Ctrl+P`) flow through `Folio.Core` contracts (`IDocumentModule`, `IDocumentConverter`, `IDocumentSession`, `IPrintService`) composed at startup in `Folio.Desktop`.

```mermaid
flowchart TD
    Shell["Folio.Desktop (DI Host, Shell, SystemPrintService)"]
    UI["Folio.UI (Themes, Tabs, Home Tab, Ctrl+K Palette)"]
    Core["Folio.Core (Contracts, Undo/Redo, Registries)"]

    PdfUI["Folio.Pdf.UI"]
    PdfCore["Folio.Pdf.Core (Render Scheduler, LRU, Writer, Search)"]

    SheetsUI["Folio.Sheets.UI (Virtualized Grid, Ribbon, Sheet Tabs)"]
    SheetsCore["Folio.Sheets.Core (AST, DAG, ~40 Fns, ClosedXML .xlsx)"]

    WriterUI["Folio.Writer.UI (A4 Paper Canvas, Word Ribbon)"]
    WriterCore["Folio.Writer.Core (Block Model, OpenXML .docx, PDF Export)"]

    DocsUI["Folio.Docs.UI (Split Editor, TOC, Live Preview)"]
    DocsCore["Folio.Docs.Core (GFM AST, HTML5 & PDF Export)"]

    PhotosUI["Folio.Photos.UI (Pan/Zoom Canvas, Histogram, Inspector)"]
    PhotosCore["Folio.Photos.Core (SkiaSharp Pipeline, EXIF, PDF Export)"]

    SlidesUI["Folio.Slides.UI (16:9 Stage, Rail, F5 Presenter)"]
    SlidesCore["Folio.Slides.Core (OpenXML .pptx, Themes, PDF Export)"]

    ArchiveUI["Folio.Archive.UI (Breadcrumbs, Filter, Table)"]
    ArchiveCore["Folio.Archive.Core (ZIP/TAR/GZ, Zip-Slip Guard)"]

    DiffUI["Folio.Diff.UI (Side-by-Side, Unified, Edit)"]
    DiffCore["Folio.Diff.Core (Myers O(ND), PDF Text, .patch)"]

    DesignUI["Folio.Design.UI (Infinite Canvas, Layers, CSS Inspector)"]
    DesignCore["Folio.Design.Core (Auto-Layout, Routing, Mermaid, SVG/PNG/PDF)"]

    Shell --> UI
    Shell --> PdfUI
    Shell --> SheetsUI
    Shell --> WriterUI
    Shell --> DocsUI
    Shell --> PhotosUI
    Shell --> SlidesUI
    Shell --> ArchiveUI
    Shell --> DiffUI
    Shell --> DesignUI
    UI --> Core
    PdfUI --> PdfCore
    PdfUI --> UI
    PdfCore --> Core
    SheetsUI --> SheetsCore
    SheetsUI --> UI
    SheetsCore --> Core
    WriterUI --> WriterCore
    WriterUI --> UI
    WriterCore --> Core
    DocsUI --> DocsCore
    DocsUI --> UI
    DocsCore --> Core
    PhotosUI --> PhotosCore
    PhotosUI --> UI
    PhotosCore --> Core
    SlidesUI --> SlidesCore
    SlidesUI --> UI
    SlidesCore --> Core
    ArchiveUI --> ArchiveCore
    ArchiveUI --> UI
    ArchiveCore --> Core
    DiffUI --> DiffCore
    DiffUI --> UI
    DiffCore --> Core
    DesignUI --> DesignCore
    DesignUI --> UI
    DesignCore --> Core
```

## Key Engineering Decisions (ADRs)

### 1. Single-Consumer Priority Render Scheduler for PDFium
* **Problem:** Google's `PDFium` (wrapped by `PDFtoImage`) is **not thread-safe**. Invoking it concurrently from UI/thread-pool tasks triggers native access violations.
* **Decision:** `PdfRenderScheduler` owns a dedicated background worker thread backed by a `PriorityQueue` (`VisibleViewport` > `AdjacentPrefetch` > `Thumbnail`) with `CancellationToken` preemption and a byte-bounded `LruCache<RenderKey, RenderedPage>` (192 MB default).
* **Result:** Scrolling a multi-hundred-page PDF never freezes the UI, never calls PDFium concurrently (verified by parallel stress test), and stays within a strict RAM budget.

### 2. Pinning `PDFsharp` to `6.2.4`
* **Problem:** `PDFsharp 6.5.0` switched from MIT to dual **AGPL-3.0 / Commercial** licensing and throws `PdfSharpLicenseException` at runtime without a license key.
* **Decision:** Pin `PDFsharp` to `6.2.4` (the final pure MIT release) in `Directory.Packages.props`, alongside MIT-licensed `ClosedXML` (`0.105.1`) and `DocumentFormat.OpenXml` (`3.5.1`), keeping the entire dependency tree strictly permissive (MIT / Apache 2.0 / BSD).

### 3. Verified High-DPI Burn-In Redaction (Not a Fake Black Box)
* **Problem:** Drawing a black rectangle over PDF text leaves the underlying text stream copy-pasteable and searchable.
* **Decision:** On save, only pages containing `RedactionAnnotation`s are rendered at 240 DPI (serialized safely through `IPdfRenderScheduler`), masked pixels are permanently zeroed in the BGRA buffer, and those pages are rebuilt as PNG-backed pages — while all untouched pages remain 100% vector. An automated `PdfPig` integration test verifies redacted strings cannot be extracted.

### 4. From-Scratch Formula Engine & Incremental DAG Recalculation
* **Problem:** Wrapping a large spreadsheet engine hides algorithmic complexity, while users still expect real Excel `.xlsx` files.
* **Decision:** `Folio.Sheets.Core` owns its own lexer, recursive-descent parser (with operator precedence and right-associative `^`), immutable `record` AST, ~40-function evaluator, `DependencyGraph` (Kahn's algorithm topological sort on only the affected subgraph), cycle detection (`#CYCLE!` with automatic recovery), and sparse cell/style storage. `ClosedXML` is used strictly at the I/O boundary (`SheetSerializer`) to load/save real multi-sheet `.xlsx` workbooks via streams (so atomic `.folio.tmp` → `File.Move` remains intact).

### 5. Separate `Folio Writer` (`.docx`) and `Folio Markdown` (`.md`)
* **Decision:** Rather than overloading a Markdown editor with Word metaphors, `Folio.Docs` was focused on GitHub-Flavored Markdown (GFM tables, task lists, TOC outline, HTML5 & PDF export), while `Folio.Writer` provides a dedicated block-based A4 page canvas backed by `DocumentFormat.OpenXml` for standard `.docx` interoperability (styles, numbering definitions, typography, and tables).

### 6. Universal Printing & Home Tab Sentinel
* **Decision:** `IDocumentSession.PrepareForPrintAsync()` returns a `PrintableDocument(PdfFilePath, DeleteAfterPrint)` so `MainWindowViewModel` can print any module uniformly without knowing its format. Similarly, `HomeDocumentSession` is a lightweight sentinel session (`folio.home`) so the Welcome view lives inside the standard tab strip and is cleanly replaced in place when a file or template is opened from it.

### 7. `Folio Photos` Shared SkiaSharp Pipeline & Zero-Dependency EXIF
* **Decision:** `Folio.Photos.Core` aligns directly on `SkiaSharp 4.159.0` (MIT, already pulled by `PDFtoImage`) and `SkiaSharp.NativeAssets.Linux.NoDependencies` so desktop builds and Ubuntu CI share one imaging binary with zero extra native dependencies. Transforms and color adjustments compose into a single 5×4 `SKColorFilter` matrix + optional `SKImageFilter.CreateBlur`, while a lightweight zero-dependency TIFF/IFD parser reads JPEG APP1 EXIF tags without pulling in GPL/metadata libraries.

### 8. Zero-New-Package `Folio Archive` & `Folio Diff` (Myers `O(ND)`)
* **Decision:** Adding two new modules — and shipping the entire **v5.0 Pro Upgrade** across all 8 modules — without expanding the NuGet dependency tree keeps supply-chain risk and build times minimal. `Folio.Archive.Core` uses built-in .NET 10 `System.IO.Compression` and `System.Formats.Tar` (streaming integrity verification, bounded quick-preview reads, recursive folder packing, and canonical OS-aware Zip-Slip validation) and delegates file opens back to `MainWindowViewModel.OpenFileAsync` via a shell callback (zero sibling module reference). `Folio.Diff.Core` implements the Myers `O(ND)` shortest-edit-script algorithm, token-level inline word LCS spans, undoable 2-way hunk merges, and recursive SHA-256 folder comparison from scratch — reusing the already-pinned `PdfPig` (`0.1.16`, Apache-2.0) solely to extract page text when comparing `.pdf` files without coupling to `Folio.Pdf.Core`.

### 9. Unified Cross-Platform Font Locator & Linux `SkiaSharp` Pin
* **Decision:** `SkiaSharp.NativeAssets.Linux` is explicitly pinned to `4.159.0` in `Directory.Packages.props` (matching `SkiaSharp 4.159.0`) to prevent transitive native ABI drift on Linux, and `Folio.Core.Services.SystemFontLocator` centralizes cross-platform font discovery (including recursive Linux `/usr/share/fonts` traversal) under a single process-wide `GlobalResolverLock` shared by all five `PDFsharp` exporters. GitHub Actions verifies every commit with a live `xvfb-run` Linux desktop smoke test across modules.

### 10. Folio v6.0 Daily-Driver Power Packs (Reusing Pinned MIT Packages)
* **Decision:** Rather than introducing new third-party dependencies, v6.0 reuses already-pinned MIT libraries strictly at I/O boundaries while keeping sibling `*.Core` modules completely decoupled:
  * **PDF (`Folio.Pdf.Core`):** References `DocumentFormat.OpenXml` (`3.5.1`) for `PdfToDocxConverter` (registered via `IDocumentConverter`) alongside `PdfBatchProcessor` (multi-file watermark/Bates/page-number/optimize/password/merge), `WhiteoutAnnotation`, Bates stamping, and rasterized `FlattenAsync`. `Folio.Pdf.UI` adds `SignaturePadControl` + `SignatureStore` (draw/type PNG signatures) and interactive `CropBox` overlay masking.
  * **Writer (`Folio.Writer.Core`):** References `ClosedXML` (`0.105.1`) for offline `MailMergeService` (`.csv`/`.xlsx` → `{{Field}}` substitution into batch `.docx`/`.pdf`), models inline spans via `WriterInlineRun` (`RichRunTextBlock` in UI), persists OOXML `WordprocessingCommentsPart` review comments, and honors `WriterPageSetup` (A4/Letter/Legal, orientation, margins) in both `.docx` and PDF export.
  * **Sheets (`Folio.Sheets.Core`):** Adds `FormulaCatalog` (live formula bar autocomplete + syntax tooltip), `PivotSummaryEngine` (group-by summary sheets), `AutoFilter` row hiding, `BorderStyle`, `MergedRanges`, `DataValidations` (all round-tripped in `.xlsx`), and custom `FreezeColumns`.
  * **Slides & Diff:** `Folio.Slides.Core` adds `SlideLayoutFactory`, native `<a:tbl>` `SlideElementKind.Table` round-trip in `.pptx`/PDF, element alignment, and `PresenterWindow` transitions + Laser Pointer (`L`) + Pen (`P`). `Folio.Diff.Core` references `DocumentFormat.OpenXml` (`3.5.1`) in `DiffTextLoader` to extract `.docx` paragraphs and tables for side-by-side comparison without referencing `Folio.Writer.Core`.

### 11. Folio v7.0 Paid-Suite Parity & Beyond (Zero New NuGet Packages, Zero Sibling Coupling)
* **Decision:** v7.0 completes deep feature parity across all 8 modules and the Suite Shell without adding a single NuGet dependency or violating module isolation:
  * **Suite Shell (`Folio.Core` / `Folio.UI` / `Folio.Desktop`):** Adds `JsonUserSettingsService` (JSON preferences, saved user templates, crash recovery manifest), `IConversionRegistry.GetAll()` powering the offline **Convert & Batch Hub**, single-visual-parent-safe **Side-by-Side Split View (`Ctrl+\`)**, subsequence **Fuzzy + MRU `Ctrl+K`** scoring, tab pinning/reopen/context controls, external file modification watching, and live cancellable status-bar job progress.
  * **Cross-Suite Converters:** `WriterToMarkdownConverter` (`.docx → .md`) and `DocToDocxConverter` (`.md → .docx`) register cleanly via `IDocumentConverter` alongside PDF/Office/Image exporters so every format pairs offline in the Convert Hub.
  * **Engine Upgrades:** Writer adds OOXML `<w:ins>`/`<w:del>` Track Changes, `<w:hyperlink>`, and `FootnotesPart`; Sheets expands to 65+ Excel functions (`XLOOKUP`, `SUMIFS`, `COUNTIFS`, `UNIQUE`, `FILTER`, statistical & date math) plus `SheetDataTools` (AutoFill, Flash Fill, ETL Cleaner); PDF adds I-Beam text selection, Measure Ruler, Regex Redact-All, Privacy Sanitize Copy, and custom Headers/Footers; Slides adds native Charts, `MarkdownToSlidesImporter`, 8-handle + rotation transforms, and `<p:transition>` reveal playback; Markdown adds YAML Frontmatter, Callouts, Footnotes, `[[wikilinks]]`, and Vault Folder Explorer; Photos adds Skia LUT Levels, Exposure/Highlights/Shadows/Tint, Straighten, non-destructive Screenshot Markup, and PDF Contact Sheets; Archive adds `FileSystemWatcher` transparent Edit-in-Place Auto-Repack, SHA-256/CRC32 inspection, and `.zip ↔ .tar ↔ .tar.gz` conversion; Diff adds `ThreeWayMerger`, `SkiaSharp` visual image pixel-delta heatmaps, `ClosedXML` spreadsheet cell/formula diff, folder sync, and `DiffToPdfRedlineExporter`.

### 12. Folio v8.0 Single-File Native Packaging, Design Studio & Full Paid-Suite Parity
* **Decision:** v8.0 eliminates release-folder DLL clutter (`PublishSingleFile=true`, `IncludeNativeLibrariesForSelfExtract=true`, `EnableCompressionInSingleFile=true`, `AssemblyName=Folio` → 1 clean `Folio.exe` + `Folio-Setup-x64.exe` Inno Setup 6 installer), introduces the **9th module (`Folio.Design.Core` + `Folio.Design.UI`)** — a Figma + draw.io hybrid vector & diagramming studio with Flex Auto-Layout, sticky orthogonal/curved connectors, Kahn topological Auto-Arrange, Mermaid diagram import, Dev Mode CSS inspection, and native `.fdesign`/`.svg`/2× `.png`/`.pdf` export — and closes the final paid-suite gaps across all 8 existing modules (Writer 2-col/watermarks/table formulas/readability/protect; Sheets Named Ranges/Goal Seek/Formula Auditing/Notes/Tables; PDF Preflight/PII presets/AcroForm Field Creator/SHA-256 Integrity Seal; Slides SmartArt/Slide Master/Morph; Markdown Force-Directed Vault Knowledge Graph/Backlinks/Typewriter/Word Goal; Photos 5-Point Tone Curve/8-Channel HSL Mixer/Clarity/Split Toning/Recipes/1-Click Screen Capture; Archive AES-256-GCM `.fvault`/Multi-Volume Split & Rejoin/ZIP Comments/Duplicate Detector; Diff Syntax Highlighting/Binary Hex Diff/Ignore Blank & Regex Rules/HTML5 Diff Report) with **zero new NuGet packages** and **162/162 passing xUnit tests**.

### 13. Folio v9.0 Writer MS Word Parity & Pro Author Studio (`.fbook` + EPUB 3.0 + KDP Print PDF)
* **Decision:** Rather than fragmenting long-form book authoring into a separate module or duplicating text-processing logic, v9.0 upgrades `Folio.Writer.Core` / `Folio.Writer.UI` in two cohesive layers unified by a single **`Document | ★ Author`** mode toggle:
  * **Part 1 — Complete MS Word Parity (`Document` Mode):** Adds `WriterWordTools` (5 Document Themes, Global Style Sheet mutation, Smart Typography/AutoCorrect, Case Conversion, Table Sort & Cell Merge, Cross-References & Captions, Alphabetical Back-of-Book Index, List of Figures/Tables, Cover Pages, and Myers-backed `.docx` Redline Compare emitting native `<w:ins>`/`<w:del>` Track Changes), `WriterSpellChecker` (offline English vocabulary + inflectional morphology + Damerau-Levenshtein transposition-aware suggestions + Custom Dictionary), `EndnotesPart` & `DifferentFirstPageHeader` (`TitlePage`) OOXML round-trip in `DocxSerializer`, Callout Cards / Drop Caps / Endnotes / Page Borders in `WriterToPdfConverter`, and `WriterRulerControl` (horizontal margin/inch ruler) + Paper Tints + Live Diagonal Watermark + Line Numbers + `¶` Formatting Marks in `WriterView`.
  * **Part 2 — Pro `★ Author Studio` (`AuthorStudio` namespace + `.fbook`):** Introduces `BookProject` (JSON `.fbook` with atomic save, Binder tree, Scrivenings view, point-in-time Snapshots, Trash/Restore, Visual Corkboard, Plot Grid + 4 Beat Templates, automated Timeline Conflict Detector, Story Bible with Mention Tracker & `StoryWebControl` relationship graph, Daily Goals/Streaks, Sprint Timer, bidirectional `.docx ↔ .fbook` sync, and cross-suite Research Binder links opening any Folio tab via `RequestOpenFile`), `ProseDiagnosticsEngine` (100% offline ProWritingAid + Hemingway + SmartEdit analyzer + `PacingChartControl`), and `BookCompileEngine` (zero-dependency **EPUB 3.0** ZIP compiler with uncompressed leading `mimetype` + `content.opf` + `nav.xhtml` + `toc.ncx`, **KDP Print-Ready Trade Paperback PDF** compiler with mirrored inside gutters & trim sizes `5×8`/`5.5×8.5`/`6×9`/`A5`/`A4`, and **Shunn Literary Agent `.docx`** compiler) — all with **zero new NuGet packages**, **zero sibling `*.Core` coupling**, **0 build warnings**, and **167/167 passing xUnit tests**.

### 14. Folio v10.0 Deep Paid-Suite Parity & Bug-Closure Sweep Across All 9 Modules
* **Decision:** Following a full line-by-line paid-software audit across all 9 modules, v10.0 closes critical silent-data-loss bugs, rendering/pipeline gaps, and missing paid features across every single module while maintaining **zero new NuGet packages**, **zero sibling `*.Core` coupling**, **0 build warnings**, and **185/185 passing xUnit tests**:
  * **Design Studio:** Live multi-select Inspector, Copy/Cut/Paste/SelectAll/Arrow Nudge/Z-Order/Flip/ZoomToSelection, Multi-Page CRUD, draggable connector endpoints + `StartArrow` + `Diamond` arrowheads, Frame drag moving contained children, Path resize scaling points, Reusable Components (`❖`/`◇`), Pinned Canvas Comments, bi-directional Mermaid import/export, Dev Mode CSS/Tailwind/SVG tabs, and 1×/2×/3×/Transparent/Selection PNG & Transparent SVG export.
  * **Writer + ★ Author Studio:** Author Studio Draft inline formatting toolbar compiled directly into styled EPUB 3.0 XHTML & Print PDF runs, exact character-offset Prose Issue spans (`StartOffset`/`Length`), Side-by-Side Snapshot Diff Compare, Corkboard inline Title/Synopsis editing, 2D Plot Grid Swimlane Matrix, Story Bible Character × Scene Appearance Matrix, Compile Studio granular typography + Live Typeset Preview; plus Writer Document Mode Live 2-Column Canvas Preview, per-revision Track Changes (`Next`/`Accept This`/`Reject This`/`All Markup` vs `Final`), and Table Border Presets + Header Shading.
  * **PDF & Sheets:** PDF fixes `DuplicatePageCommand`/`InsertPdfAsync` ID cloning, adds single-Undo `AddBatchAnnotationsCommand`, persistent `/Outlines` Bookmark Editor, encryption preservation on AcroForm saves, composite PNG export (annotations + CropBox), live Header/Footer preview, and a dedicated Preflight Compliance Inspector Drawer. Sheets fixes `SheetModel.SetCell` Named Range expansion, `#REF!` on deleted rows/cols, full `.fsheet`/PDF/Undo persistence of Notes & Named Ranges, per-sheet AutoFilter isolation, formula-preserving Copy/Paste Special (Values/Transpose), enforced Data Validation, Multi-Column Sort, Interactive Pivot Field Picker, Currency Symbol + Decimal `.xlsx` round-trip, red Note corner triangles, and Formula Audit Trace Banner.
  * **Slides, Markdown, Photos, Archive & Diff:** Slides wires 60fps `SlideMorphInterpolator` playback + `RehearsedSeconds` capture in `PresenterWindow`, `<a:schemeClr>` external theme color resolution, Slide Comments, 4-per-page PDF Handouts, and 1920×1080 PNG export. Markdown adds debounced preview + bitmap cache + typing undo coalescing, LaTeX Math & Mermaid flowchart previews, `#tags` Explorer, Create/Delete/Daily Note, smart list continuation, and interactive pan/zoom/drag `VaultGraphControl`. Photos moves HSL/Split-Tone BEFORE markups, wires `StripExifOnExport`, locks 8-handle crop aspect ratio, debounces preview off UI thread, and adds HSL Hue, Load `.fpreset`, clipboard Copy/Paste, 3s/5s delayed capture, Highlighter/Ellipse/BlurBox markups, and click-to-select/delete markups. Archive adds plain `.gz` & `.fvault` open, O(N) single-pass `.tar.gz` dedup/extract, recursive folder drag-drop, Conflict Policy, Content Grep, and 1-click Dedup ZIP. Diff adds `DiffMinimapControl`, Unified syntax+inline highlights & collapse dividers, Interactive 3-Way Conflict Resolver, Folder Diff Batch Sync (`Mirror L→R`/`Update Newer`/Exclusions), Merge All, and Show Whitespace.

### 15. Folio v11.0 — 100% Paid-Software Parity Architecture (Zero New NuGet Packages)
* **Decision:** v11.0 closes every remaining advanced roadmap item across all 9 modules (+ Author Studio) — reaching 100% checklist completion with **zero new NuGet packages**, **zero sibling `*.Core` coupling**, **0 build warnings**, and **230/230 passing xUnit tests**:
  * **Pure-C# Standards Codecs (Zero GPL/Native Bloat):** `EncryptedZipCodec` implements WinZip AES-256 AE-2 (PBKDF2-HMAC-SHA1, little-endian AES-256-CTR, 10-byte HMAC-SHA1) and PKWARE ZipCrypto natively over standard `.zip` archives; `ArchiveVaultCrypto` upgrades `.fvault` to streaming chunked AES-256-GCM (`FVAULT02`, backwards-compatible with `FVAULT01`); `ExtendedArchiveFormats` implements RFC 8878 `.zst`/`.tar.zst`, `.7z`, and RAR4/RAR5 headers in pure C# with optional `zstd`/`7z` CLI fallback for compressed payloads; and `PdfOfflineOcrEngine` performs 100% offline Skia-based glyph template segmentation and injects invisible selectable PDF text layers directly via `PDFsharp`.
  * **Real OOXML `<c:chart>` Interop & Rich Text:** Both `Folio.Sheets.Core` (`SheetSerializer`) and `Folio.Slides.Core` (`PptxSerializer`) emit and read native OpenXML `ChartPart` (`<c:chart>`) multi-series definitions across Bar, StackedBar, Line, Area, Scatter, Pie, and Donut charts without external chart libraries. Slides adds inline `SlideTextRun` rich runs (`<a:r>`, `<a:hlinkClick>`, `<a:buChar>`), a dual-monitor `PresenterConsoleWindow` synced with `PresenterWindow`, and a Slide Sorter grid.
  * **WYSIWYG Overlay Editing & Vector/Photo Controls:** Writer layers a transparent-foreground `TextBox` over `RichRunTextBlock` for live WYSIWYG inline formatting and wires draggable first-line indents & tab stops through Canvas, `.docx`, and PDF; Author Studio wraps structural/editorial mutations in `CommandHistory`. Markdown adds a recursive inline AST with cycle-guarded `![[Note#Heading]]` transclusion, collapsible callouts, GFM table column alignment, and a synchronized `MarkdownEditorHighlightControl` syntax layer. Design adds pixel rulers/draggable guides + Alt-hover redlines, radial gradients + Skia blurred drop shadows + Frame clipping, Color Tokens/Eyedropper, Vector Pen (`P`), and `SKPath.Op` Boolean Ops. Photos adds an interactive 5-point `ToneCurveControl` over the live histogram, true non-destructive crop/uncrop, Vibrance/Whites/Blacks/NR/Film Grain, Spot Healing & Local Radial Masks, and star-rated thumbnail filmstrip persistence.
  * **Large-File Patience/Histogram Diff & Visual/Binary Grids:** `MyersDiff` adds an $O(N \log N)$ Patience/Histogram anchor engine (automatically engaged when edits exceed 2,000 in `Auto` mode), `DiffDocumentSession.EditSideLine` enables undoable inline side-by-side editing, `DiffProExporter.CompareBinaryHexGrid` powers a fixed-offset 16-byte binary hex grid, and `ImageWipeCompareControl` adds interactive slider-wipe image diffing with live ΔRGB tolerance.

### 16. Folio v12.0 — Cross-Platform macOS Native Parity (`osx-arm64` / `osx-x64`) & Full-Suite Reliability Hardening
* **Decision:** Before starting the next wave of paid-pro features (`v13+`), v12.0 performs a full 35-item code audit & bug-fix sweep across every module and introduces first-class native macOS support across both Apple Silicon (`osx-arm64`) and Intel (`osx-x64`) without adding any new NuGet packages or breaking module isolation:
  * **Signed Native `.app` Bundle inside `.dmg` (Single-File Managed + Unpacked Native `.dylib`s):** While Windows (`Folio.exe`) and Linux (`Folio`) ship as self-extracting single-file binaries, macOS ships as a native `Folio.app/Contents/MacOS/` bundle inside drag-to-Applications `.dmg` disk images (`Folio-osx-arm64.dmg`, `Folio-osx-x64.dmg`) built with `PublishSingleFile=true` + `IncludeNativeLibrariesForSelfExtract=false`. Bundling all managed `.dll`s inside `Folio` while keeping native `.dylib`s (`AvaloniaNative`, `SkiaSharp`, `HarfBuzzSharp`, `PDFium`) unpacked beside `Folio` enables clean inside-out `codesign` signing (with `.NET` JIT entitlements in `installer/macos/entitlements.plist`), zero loose `.dll` subcomponents, zero temp-dir extraction overhead, Retina `Folio.icns`, Finder/Dock UTI registrations (`Info.plist`), and `IActivatableLifetime` file-open handoff.
  * **OS-Aware Desktop Services & APFS Safety:** Added macOS native `<NativeMenu>` top menu bar, `⌘` shortcut labels, `open -R` Reveal in Finder, `screencapture` screen capture, macOS Preview printing, `/System/Library/Fonts` + `/Library/Fonts` resolution (removing hardcoded `"Segoe UI"` from custom Skia/Avalonia canvases), and APFS-safe case-insensitive path comparisons alongside macOS Homebrew `/opt/homebrew/bin` detection for optional `7zz`/`zstd` CLI tools.
  * **35 End-to-End Reliability Fixes Across All 9 Modules + Shell:** Real crash-recovery snapshots for dirty unsaved tabs (`TryWriteRecoverySnapshotAsync`); editable-copy template opening; PDF password-protected search/DOCX/export, `/Annots` delete/edit, `Bates + Merge` rotation preservation, OCR auto-save/search refresh; Sheets full-workbook `CalculateAll`, `AutoFilter` undo & cross-sheet safety, `SheetSerializer` chart/border/merge fidelity; Writer/Author Studio `AuthorStudio` Undo/Redo for all inspector/binder mutations, WYSIWYG caret/alignment fidelity, PDF column/callout/drop-cap fixes; Slides `<c:chart>` multi-series `.pptx` reload, Presenter Console monitor positioning & timer sync; Design multi-contour boolean `EvenOdd` paths, cross-page Component Sync, `CancelPenPath` on `Escape`, coalesced opacity undo; Photos crop-space coordinate mapping for Spot Heal / Radial Mask / Markup, live drag previews, spatial-preserving presets, uncapped filmstrip; Markdown full `MathBlock`/`TransclusionBlock`/inline DOCX/PDF/HTML export parity, isolated read-only transclusion checkboxes, uniform-width editor highlight metrics, live Vault Graph refresh & 2-step delete guard; Archive password propagation through every extract/search/checksum/verify/convert operation + universal AES-256 ZIP creation + `.tzst` registration; and Diff accurate blank-line-preserving `MergeHunk`, debounced image tolerance, paged `±1 MB` hex viewer with per-byte highlighting, RFC 4180 CSV diff parsing, and re-entrant inline-edit guard — verified with **0 Warning(s), 0 Error(s)** and **240/240 automated xUnit tests** across Windows, Linux, and macOS CI.
