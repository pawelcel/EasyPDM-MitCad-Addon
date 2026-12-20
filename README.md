# EasyPDM for MitCad

EasyPDM for [MitCad](https://github.com/mitcad/Mitcad): upload the design open in MitCad to an
[EasyPDM](https://github.com/pawelcel/EasyPDM) server — a small, self-hosted PDM — and download it back
with its linked parts. MitCad 0.94 or later, EasyPDM 26.12.1 or later.

**Early version: not released yet.**

MitCad has no plugins, so EasyPDM's commands are in the menu of an **icon in the system tray**. They
work on the design open in MitCad's window; nothing has to be set up in MitCad.

## Setting it up

1. Start `easypdm-mitcad` (one file, nothing to install). Its icon appears in the system tray.
2. **Log in…** in its menu: give the server's address and allow the sign-in in the browser.
3. **Start with the computer**, so it is always there.

If the server has a list of allowed file types (Settings → File storage), add `.mitcad` to it.

## What you get

| | |
|---|---|
| **Upload** | Saves the open design and sends it: the file, a STEP, a picture, the 3D view, the mass and the first drawing as a PDF. A new design gets its number in the browser; later uploads go straight to its item. Linked designs go first, each as its own item, and the BOM is filled in from how many times each is placed |
| **Download** | Picks an item in the browser, saves it with its linked designs and opens it in MitCad. A file you have changed since is kept under another name, never overwritten |
| **Report a problem** | Opens the design's item in the browser with EasyPDM's report form on it (EasyPDM 26.12.18) |
| **Folder…** | Chooses once where downloads are saved |

A released item asks what changes and starts a new revision. A design saved under another name asks
whether it is a new version of the same item or an item of its own.

The mass is sent when every body has a material in MitCad. EasyPDM's drawing title block is not
there yet.

The same commands work in a terminal: `easypdm-mitcad help`.

## More

How it works and how to build it: [`docs/DEVELOPMENT.md`](docs/DEVELOPMENT.md). Problems and ideas:
issues of this repository. Security: [`SECURITY.md`](SECURITY.md). Licence: [MIT](LICENSE).
