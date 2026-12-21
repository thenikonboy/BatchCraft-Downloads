# BatchCraft 2.3.0 release status — 2026-12-21

## Security, Licensing & Update Reliability

- Installed builds select the standard Setup EXE (`BatchCraft-Setup-v2.3.0-win-x64.exe`); portable builds select the ZIP package (`BatchCraft-v2.3.0-win-x64.zip`).
- A valid GitHub SHA-256 digest is mandatory and verified after download; mismatched or partial downloads are deleted immediately.
- Portable updates create a rollback backup before replacing binaries.
- Offline ECDSA P-256 + SHA-256 license verification (`BCPRO-...`) connected directly with Multi-App LicenseVault (`F661:08C5:0C2A:DC02`).
- NuGet security audit (`NuGetAuditMode=all`) enabled across all projects.

## Highlights in v2.3.0

- **Free & PRO Edition Architecture (฿199 Lifetime Upgrade)**: Core everyday PDF tools remain free forever; PRO unlocks advanced power tools via offline ECDSA P-256 keys (`BCPRO-...`), PromptPay Thai QR payment card, and built-in slip/feedback relay.
- **Next-Gen UI Visual Polish**: Windows 11 DWM Dark/Light native themed titlebar & rounded corners across all 8 themes, gradient brand logo badge, animated dashed glowing drop zones, designer dot-grid preview canvas with elevated paper drop shadows, custom slim pill scrollbars/comboboxes, smooth tab transitions, and floating Toast notifications.
- **Tiled Pattern Watermarks & Official Thai Rubber Stamps**: Repeating diagonal grid watermarks, double-framed rubber stamps, official Thai `"สำเนาถูกต้อง + ลงชื่อ + วันที่ พ.ศ."` stamp, circular seals, and transparent PNG logo watermarks with live preview overlay.
- **Interactive E-Signature & True PDF Redaction Studio**: Draw handwritten signatures in blue/black/red ink, import signature photos with automatic white-background removal, stamp dates, and apply permanent pixel-burned True PDF Redaction.
- **PRO Power Suite**:
  - **Compress PDF** (3 presets + Grayscale + live size reduction %).
  - **Page Numbers, Headers & Decorative Page Borders** (Single line, Double formal frame, Modern corner marks, header/footer divider bars, skip cover page).
  - **Visual Page Organizer & Delete Pages** (Thumbnail grid to reorder, rotate, and delete pages).
  - **Normalize to A4, Auto-Crop Scanner Margins & N-up Layout** (`2-in-1` and `4-in-1` sheets).
  - **Offline Thai/English OCR** powered locally by Windows Media OCR Engine.
  - **One-Click Workflow Recipes** chaining multi-step pipelines across batch files in one click.
  - **PDF Metadata Cleaner/Editor, WebP support, Drag-and-Drop File Reordering, Cancel Button (`CancellationToken`), and Windows Explorer Context Menu**.

## Verification

- Automated test suite: **58 / 58 tests passed (100%)**.
- Release build: **0 warnings, 0 errors**.
- Self-contained Windows x64 publish & Inno Setup installer verified.
