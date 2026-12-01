# Lanes view for the page canvas -- what shipped

Branch `lanes-stage2`, cut from `lanes-prototype`. Written 2026-12-01. The reasons behind the design are
in `CLAUDE.md` under "Lanes: one row per document"; this is the record of the second stage.

## What changed since the prototype

| Item | Result |
| --- | --- |
| Findings from the Narrator / contrast-theme session | **Not done.** The findings in the brief were still the placeholder: the session had not happened, so nothing was guessed. The `ExpandCollapseState` property-changed event was left with that item, as the brief asked. |
| Switching in place | Done. `DesktopForm.SwitchCanvas`; the window is no longer rebuilt, the selection stays, the pages that were on screen are scrolled back into view. |
| One copy of the drawing | Done. `PageCanvasPainter` + `PageCanvasGeometry`. Grid pixels unchanged (below). |
| No documents | Wrapped rows (`LaneLayout.IsWrapped`), not a disabled toggle. |
| Scroll bar of a lane | Drawn, with hover, a 16 epx hit area, paging in the track, and an edge fade. A native bar per lane was weighed and rejected. |
| Cost while a scan arrives | Measured; no change justified (numbers in `CLAUDE.md`). |
| Right to left | Done, mirrored at the view's edge; checked with the Hebrew UI. |
| Icon, setting, lock | `document_lanes` (Fluent `layout_row_two`) through the generator; check box in the settings dialog; the administrator lock works through the generic `mode="override"` path, pinned by `DocumentLanesConfigTests`. |
| File drop, horizontal pan, mixed DPI | See "What was verified". |
| Bench hook, prototype markers | Removed. |

## What was verified, and how

On screen with the fake scanner (`NAPS2_TEST_DATA`, a profile of my own, no upload target), Debug build,
window 1800 x 1000 at 200 % scaling, driven by synthetic input and UI Automation:

- **The grid did not change.** The same scan (50 and 200 pages, 6 documents) in a build of
  `lanes-prototype` and in this one, compared pixel by pixel over the canvas: plain, with page numbers,
  with a page selected, with a document collapsed -- 0 differing pixels in all eight, except the 200-page
  "selected" shot, where the older build had not repainted the selection yet when the shot was taken (its
  "collapsed" shot, which includes the selection, is identical). The 10-page set was identical in all four.
- Switching in place from the toolbar button and from the settings dialog, both ways; the selection stays
  and the window handle does not change.
- Pages without a document wrap into rows; the toggle stays available.
- Hover and drag on a lane's scroll bar, the edge fade, a horizontal wheel over a lane (a synthetic
  `MOUSEEVENTF_HWHEEL`, not a real touchpad).
- A file dragged out of a window of another process onto the canvas: its pages arrive as one lane of pages
  that belong to no document, at the end, as in the grid.
- Hebrew UI: headings, pages, the lane's scroll thumb and the vertical bar are mirrored.
- 49 tests on `LaneLayout` (10 new: wrapping, reflow, the thumb), 6 on `PageCanvasGeometry`, 4 on the lock.

Screenshots: `stage2-grid-{10,50,200}.png`, `stage2-lanes-{10,50,200}.png`, and the wrapped, right-to-left
and scroll-bar-hover cases.

## What was not verified

- **Narrator, and a Windows contrast theme** -- an agent may not start the one or switch the other.
- **Mixed DPI**: only one monitor at 200 % was available. The view takes its scale from
  `AttachDpiDependency` like the grid; a move to a monitor of another scale was not tried.
- **Touch and a real precision touchpad.** The wheel handler does not assume whole notches.
- Right to left was looked at, not driven: the arrow keys, drag and drop and the rubber band were not
  exercised in Hebrew.
- The cost of a scan of thousands of pages (see `CLAUDE.md`).

## Left alone

- The "Saving ...pdf" progress notifications still stay on screen after the files are written. Six of them
  push the corner buttons off the bottom of the window, which is why the harness drove those buttons through
  UI Automation. Pre-existing, in both views.
- A heading still cannot take keyboard focus; Mod+PageUp/PageDown and the UI Automation patterns reach it.
- The document list's tooltip reading `System.Object[]` from the prototype's notes was not looked at.
