# ScanMe changelog

The full release notes for a version, in a form that can be handed to a customer, live under
[`docs/releases/`](docs/releases/). This file summarises them.

Before this file, the changelog of NAPS2 — the project ScanMe builds on — stood here. It remains
available at https://github.com/cyanfish/naps2/blob/master/CHANGELOG.md

---

## 1.2.0.0 — 1 December 2026

Full notes: [`docs/releases/1.2.0.0.md`](docs/releases/1.2.0.0.md)

- New: every document can be shown as one row of pages that scrolls sideways (off by default; button beside
  the page-number button, or **Show each document as one row** in Settings; lockable by an administrator).
- New: documents can be collapsed to their first page, and Ctrl+Page Up / Ctrl+Page Down jump from document
  to document.
- New: pasted pages go behind the selection and join its document; **Split document here** and **Merge with
  previous document** repair a missed or wrong separator.
- New: the window names the step a batch is in while it is filed, and a run of documents shows one
  notification instead of one each.
- Improved: a scanned stack is filed three to four times faster (300 dpi 153 → 517 pages a minute, 600 dpi
  63 → 247), with the same barcode results and the same page order.
- Improved: a new look in up in blue's design language, a toolbar ordered by the work, Windows contrast
  themes respected, brief motion for new, filed and removed documents.
- Improved: cleaner thumbnails, and the console reports what each page cost and when a blank page was dropped.
- Fixed: "Saving ..." notifications stayed on screen for ever after a quick local write, beside documents that
  already read "Filed locally". Only the notification was wrong; the files were written correctly.

---

## 1.1.2.0 — 16 September 2026

Full notes: [`docs/releases/1.1.2.0.md`](docs/releases/1.1.2.0.md)

- Fixed: when a scan produced a single document, the scan window drew its last page under a separate
  "Default" heading instead of under the document. Only the picture was wrong — the document list, the
  page count in the heading and the filed or uploaded file always had every page.
- Fixed: clicking a document's heading could select the wrong pages in the same situation.

---

## 1.1.1.0 — 27 August 2026

Full notes: [`docs/releases/1.1.1.0.md`](docs/releases/1.1.1.0.md)

- Profiles can be exported to a file and imported on another machine, from buttons in the Profiles window.
  An import adds rather than overwrites, and numbers a name that is already in use.
- The SAP password and the SharePoint client secret never travel with a profile, in either direction, and
  the import names the profiles that still need one entered.
- The SAP upload has its own sign-in and upload time limits, both editable in the SAP connection dialog,
  in place of one 60-second limit that covered everything at once.
- The progress bar keeps moving while SAP archives the document, and the status line counts the seconds.
- The console reports the transfer itself — size, sign-in, retry, timeout — and says which side of it ran
  out of time.
- A stored SAP password shows as five dots, and clearing the box now removes it.
- Fixed: a SAP upload that timed out was sent again, filing up to three copies under one barcode.
- Fixed: a SAP that did not answer was reported as an upload the operator had cancelled.

---

## 1.1.0.0 — 20 August 2026

Full notes: [`docs/releases/1.1.0.0.md`](docs/releases/1.1.0.0.md)

- The pages in the scan window are grouped by the document they belong to, each section headed with the
  file it will be filed as, its page count and its status.
- A page can be moved into another document by dragging it there; documents can be split and merged from
  the context menu or with Ctrl+Shift+T and Ctrl+Shift+M. The identification follows the pages, and a
  value typed in by hand survives it.
- "Erledigte entfernen" clears the finished documents out of the list and their pages out of the window.
- Barcode detection can be restricted to one part of the page, drawn on a page in the profile settings.
  Off for every profile that already exists.
- Edits that are refused — pages of an archived document, moving pages between profiles — now say so
  instead of silently doing nothing.
- Only documents that reached an archive are locked; a save-only profile can still correct its pages, and
  a correction puts the document back into the queue and writes the corrected version next to the old one.
- A correction reaches the document list and the section heading as it is typed.
- Page edits made in the window reach the archived file.
- Fixed: changing the interface language killed the application.
- Fixed: a profile that only files locally reported a failed upload for a document that had been filed
  exactly as asked.
- Fixed: picking a detected barcode blanked the inspector and cleared the selection.
- Fixed: several ways a drag between documents landed the pages in the wrong one.

---

## 1.0.16.0 — 18 August 2026

First public release. Full notes: [`docs/releases/1.0.16.0.md`](docs/releases/1.0.16.0.md)

- Scanning from WIA, TWAIN and ESCL devices to PDF, TIFF, JPEG or PNG, optionally with OCR.
- Automatic document separation at Code 39, Code 128, EAN/UPC and patch-T separator sheets. A repeated
  barcode continues the document instead of starting a copy of it.
- The separating barcode is the value the document is filed under: it names the file, decides the
  SharePoint folder and supplies the SAP object key.
- Upload to SharePoint through Microsoft Graph and to the SAP archive through ArchiveLink. If one target
  is down, the other is still served.
- Document list with inspector: check and correct the identification before archiving. A failed upload
  stays in the list and can be retried.
- Diagnostic console logging every step — including when a step deliberately does nothing.
- German-language interface in the Windows 11 Fluent style, light and dark.
- The installer creates a Start menu entry again, names "up in blue GmbH" as the publisher, and shows
  ScanMe's licence.
- The About dialog was redesigned.
