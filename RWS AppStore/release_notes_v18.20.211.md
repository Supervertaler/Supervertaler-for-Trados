# RWS App Store Manager - v18.20.211

Three builds ship from this one release (identical feature set, distinct
version numbers so the App Store never sees a collision):

| Build | Version number | Min studio | Max studio | Checksum (SHA-256) |
|-------|----------------|------------|------------|--------------------|
| Studio 2022 | `17.20.211.0` | `17.0` | `17.9` | `33996257d87d1cccdeda3037cdd874031d39326fb69239c82f5db56151ca2f2f` |
| Studio 2024 | `18.20.211.0` | `18.0` | `18.9` | `f9408f6fc7ef0d8f924b18fe4982533664265180a911ca7474eb20d1fe002e0d` |
| Studio 2026 | `19.20.211.0` | `19.0` | `19.9` | `79a7ff8c00e22a558db0d4542a0f5444db48bb951e382296bc2b2e846c644aae` |

---

## Changelog

Paste everything between the two rules into the Changelog tab, as it is.

---

New:
- AI Assistant chat: a PDF goes to the AI as the PDF itself, or as its text only: your choice.
- TermLens shows the segment's comments, readable at a glance.
- The Ctrl tap for the TermLens popup is back, as an option.
- You can take a project's memory bank away again: pick "(no project bank)" at the top of the SuperMemory dropdown.
- The example project now has two drawings, so you can try FigureLens on it.

Changed:
- A long chat no longer pays for an attached document again and again.
- PDF bytes are not kept in the saved chat.
- PDF text is now read with PdfPig instead of iTextSharp.
- Quick Add no longer appends to your active translation prompt unless you tick the box.
- New projects go where Studio puts its own.

Fixed: 4 fixes.

Full changelog: https://supervertaler.com/changelog/trados/#v18.20.211

Supervertaler missing after the update? See https://docs.supervertaler.com/trados/troubleshooting/#the-installer-finishes-but-the-plugin-never-appears

---
