# Documents as rows -- what shipped, and what was checked

2026-12-01. The reasons behind the design are in `CLAUDE.md` under "Lanes: one row per document"; this
is the record of what was verified and how. It replaces the assessment that went with the earlier
stages. Screenshots are in `2026-12-01-document-lanes/`.

## What shipped

A second view of the page canvas: every document is one row of pages that scrolls sideways on its own.
It is off by default. It is switched by the button beside the page-number button and by "Show each
document as one row" in Settings, both the same setting (`ShowDocumentLanes`), and an administrator can
lock it either way with `mode="override"` in `appsettings.xml`. `LaneLayout` says where everything is
and what a point means, `WinFormsLanesView` draws and takes the input, `LanesAutomation` is what a
screen reader sees, and `PageCanvasPainter` draws pages and headings for both views.

In this last round:

| Item | Result |
| --- | --- |
| 1. Fix what the Narrator / contrast-theme findings name | **Not done: there are no findings.** No such session has happened; neither the repository, its history nor the brief holds any. Nothing was guessed. |
| 2. `ExpandCollapseState` event | Done. Read back by a native `IUIAutomation` client in its own process. |
| 3. Headings and the keyboard | Decided: a heading does not take focus. The reasons are in `CLAUDE.md`. |
| 4. Right to left | Driven in Hebrew; the rows needed no fix. The mirroring moved into `LaneLayout.MirrorX`/`Mirror` and is under test. Found and fixed on the way: **a crash on removing a control in a right-to-left window** (`WinFormsEtoPlatform.AttachDpiDependency`). |
| 5. Mixed DPI, touch, touchpad | Touch: found and fixed (a sideways swipe moved a page). Mixed DPI and a real touchpad: not possible here, see below. |
| 6. Cost while a scan arrives | Measured at 1000 pages; no change justified. Numbers in `CLAUDE.md`. |
| 7. Release notes | `docs/releases/unreleased.md`, "Added -- documents as rows". |
| 8. German UI, Release build | Checked. |
| 9. This record | The earlier assessment and the screenshots nothing refers to any more are removed. |

## How it was checked

A Debug and a Release build, launched with `NAPS2_TEST_DATA` pointing at a folder of its own, a
hand-built profile that saves locally and uploads nowhere, and a fake ESCL scanner (a throwaway test in
`NAPS2.Sdk.Tests`, deleted afterwards) serving documents with a Code 39 cover sheet each -- 6 x 5 pages
for the interaction checks, 50 x 20 for the measurements. Everything was driven from a small driver
program in a process of its own: `SendInput` for mouse and keys, `InjectTouchInput` for touch, a native
`IUIAutomation` client (`TlbImp` of `UIAutomationCore.dll`) to read the tree and the events a screen
reader gets, and `CopyFromScreen` over the window for pictures. Page positions came from the UI
Automation tree, so every check below reads back the selection and the document a page belongs to rather
than looking at a picture.

### Right to left (Hebrew)

- Left arrow goes to the next page, Right to the previous one; Down keeps the column; Home and End;
  Shift+Left extends the selection. Moving to a page cut off at the left edge scrolls the row so the
  page is whole.
- A row scrolled towards its end has its thumb on the left and its edge fade on the right, where it
  goes on (`final-rtl-scrolled.png`).
- Horizontal wheel: tilting right moves towards the start of the row, tilting left towards its end. The
  vertical wheel scrolls only vertically. Dragging the thumb right goes towards the start and leaves the
  selection alone.
- Drops, each read back from the tree afterwards. The right half of a document's first page: the page
  becomes its first page, and the drop bar is drawn on the right of that page
  (`final-rtl-drop-before.png`). The left half of a document's last page: the page joins it at the end.
  Empty space to the left of a row's last page: joins that document at the end. A document's heading:
  the front of that document. These are the grid's answers, mirrored.
- The rubber band is drawn where the pointer went and selects what it covers
  (`final-rtl-band.png`).
- `LaneLayoutTests` now pins this: through `MirrorX`, the right half of a page on screen is before it.

### Collapsing, as a screen reader hears it

Collapsing through the heading's mark, `Alt+Shift+-` and a client's own `Collapse`, and expanding
through the mark and `Expand`: each raised exactly one `ExpandCollapseState` change on the document's
group, with the right document and the new value, next to the structure change that was already there.

### Touch

With no touch screen available, touch was injected with `InjectTouchInput`. Before the fix, a sideways
swipe across a row picked up the page under the finger and dropped it further along -- in the grid as
well, which scrolls up and down by touch and nothing else. After it, in Hebrew: a tap selects the page
under the finger, a vertical swipe scrolls the canvas, and a sideways swipe scrolls only the row it
started on, in both directions, with no page moved and the selection unchanged.

### Cost while a scan arrives

1000 pages in 50 documents: the rows' worst canvas update was 21 ms and their own layout 22 ms at most,
against 72 ms for the grid's worst update. The full numbers are in `CLAUDE.md`. Neither view stopped
responding at all over two 1000-page scans each, polled every two seconds from outside.

### German (Release build)

Headings ("5 Seiten · Lokal abgelegt."), the settings check box ("Jedes Dokument als eine Zeile
anzeigen"), the toggle's accessible name ("Dokumente als Zeilen, ein"), the canvas ("Seiten"), pages
("Seite 1 von 20, ORDER0001.16.pdf") and a collapsed document ("ORDER0003.16.pdf, eingeklappt, 5 Seiten")
(`final-lanes-de.png`).

### The grid's pixels

`PageCanvasPainter` was not touched in this round, so the earlier comparison stands: the 10-, 50- and
200-page canvases of a build without the rows and of the build with them, plain, with page numbers,
selected and collapsed, did not differ (`stage2-grid-*.png`, `stage2-lanes-*.png`). The other change that
reaches the grid, the guard in `AttachDpiDependency`, only applies to a control that is in no window.

### Tests

`LaneLayoutTests`: 59, 10 of them new (right to left, the touch pan). `dotnet test NAPS2.Lib.Tests`: 508
pass, and the 5 failures are the known ones listed in `CLAUDE.md`. `ScanMe.sln` builds in Debug and
Release without errors and without a warning from this work.

## Still not verified

- **Narrator and a Windows contrast theme.** An agent may not start the one or switch the other. The
  tree and the events Narrator would read were checked with a UI Automation client; what Narrator says
  of them was not.
- **A second monitor at another scale.** Only one monitor, at 200 %, was available.
- **A real touch screen and a precision touchpad.** Touch was injected; a touchpad pan was only ever a
  synthetic horizontal wheel. Press-and-hold for the context menu was not tried.
- **The toolbar button's tooltip** was not hovered in German; it is the same string as the settings
  check box, which was.

## Found and left alone

- **A tool that searches the whole window through UI Automation can make the app stop responding** when
  thousands of pages are loaded. Repeated full-window searches at 2000 pages kept timing out, and the
  window was "not responding" for minutes while they ran. A full walk of the canvas itself, 50 documents
  and 1000 pages with names and rectangles, takes 1.5 s; which part of the window makes the full search
  slow was not determined.
- **A canvas update of 837 ms**, seen once with 2000 pages, while recovered pages were still loading and
  a scan was arriving at the same time. Not reproduced in three runs; the recovery on its own cost 7 ms an
  update.
- After pages are moved, keyboard focus stays at the position rather than with the page that moved. The
  grid does the same, because its diffs replace items in place.
- The "Saving ...pdf" cards stay on screen after the files are written and push the corner buttons off
  the bottom of the window (known from the earlier stages, both views).
- The first scan after a fresh launch sometimes fails with "connection to the scanner was lost" against
  the fake scanner; the second works.
- The inspector heading is cut off at panel width in German ("Ausgewähltes Doku...") and in Hebrew.
- `SixLabors.ImageSharp` 3.1.11 now carries NuGet advisories (NU1902/NU1903) in `NAPS2.Images.ImageSharp`
  and `NAPS2.App.Tests`.

## Screenshots

- `stage2-grid-{10,50,200}.png`, `stage2-lanes-{10,50,200}.png` -- the same scans in both views, from the
  grid comparison.
- `stage2-lanes-wrapped.png`, `stage2-lanes-scrollbar-hover.png`, `stage2-lanes-rtl.png` -- pages with no
  document, a row's scroll bar under the pointer, the Hebrew window.
- `final-rtl-scrolled.png`, `final-rtl-drop-before.png`, `final-rtl-band.png` -- the right-to-left checks
  above.
- `final-lanes-de.png` -- the German Release build, one document collapsed.
