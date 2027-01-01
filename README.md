<a href="#setting-it-up"><img src="docs/images/banner.png" alt="EasyPDM for MitCad — upload and download your designs, with their linked parts. Free, open source." width="100%"></a>

# EasyPDM for MitCad

[<img src="https://cdn.buymeacoffee.com/buttons/v2/default-yellow.png" alt="Buy Me A Coffee" width="136">](https://buymeacoffee.com/easypdm)

[![Release](https://img.shields.io/github/v/release/pawelcel/EasyPDM-MitCad-Addon?label=release)](https://github.com/pawelcel/EasyPDM-MitCad-Addon/releases/latest) [![License: MIT](https://img.shields.io/github/license/pawelcel/EasyPDM-MitCad-Addon)](LICENSE) [![Build](https://img.shields.io/github/actions/workflow/status/pawelcel/EasyPDM-MitCad-Addon/check.yml?branch=main&label=build)](https://github.com/pawelcel/EasyPDM-MitCad-Addon/actions/workflows/check.yml) [![Wiki](https://img.shields.io/badge/docs-wiki-blue)](https://github.com/pawelcel/EasyPDM-MitCad-Addon/wiki)

EasyPDM for [MitCad](https://github.com/mitcad/Mitcad): upload the design open in MitCad to an
[EasyPDM](https://github.com/pawelcel/EasyPDM) server — a small, self-hosted PDM — and download it back
with its linked parts. MitCad 0.94 or later, an EasyPDM server from 26.12.1.

![MitCad with an assembly downloaded from EasyPDM: the components in its tree carry their EasyPDM numbers and revisions](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM-MitCad-Addon/images/mitcad-window.png)

**Everything step by step, with screenshots: [the wiki](https://github.com/pawelcel/EasyPDM-MitCad-Addon/wiki).**

MitCad has no plugins, so EasyPDM's commands are in the menu of an **icon in the system tray**. They
work on the design open in MitCad's window; nothing has to be set up in MitCad.

## Setting it up

Get the zip for Windows or Linux from the
[latest release](https://github.com/pawelcel/EasyPDM-MitCad-Addon/releases/latest), unpack it, and:

1. Start `easypdm-mitcad` (one file, nothing to install). Its icon appears in the system tray.
2. **Log in…** in its menu: give the server's address and allow the sign-in in the browser.
3. **Start with the computer**, so it is always there.

If the server has a list of allowed file types (Settings → File storage), add `.mitcad` to it.

Step by step: [Installation](https://github.com/pawelcel/EasyPDM-MitCad-Addon/wiki/Installation).

## What you get

| | |
|---|---|
| **Upload** | Saves the open design and sends it: the file, a STEP, a picture, the 3D view, the mass, the material and the first drawing as a PDF. A new design gets its number in the browser; later uploads go straight to its item. Linked designs go first, each as its own item, and the BOM is filled in from how many times each is placed |
| **Download** | Picks an item in the browser, saves it with its linked designs and opens it in MitCad, with the components named after their EasyPDM files. A file you have changed since is kept under another name, never overwritten |
| **Report a problem** | Opens the design's item in the browser with EasyPDM's report form on it (EasyPDM 26.12.18) |
| **Lock / release lock** | Locks the open design's item for you, or releases your lock |
| **Candidate** | While it is on, Upload leaves the item as it is and puts your design beside it; the project's lead picks the one that becomes valid (needs EasyPDM 27.1.2) |
| **Folder…** | Chooses once where downloads are saved |

A released item asks what changes and starts a new revision. A design saved under another name asks
whether it is a new version of the same item or an item of its own. The transfer panel's **Cancel**
in the browser stops an upload or a download before its next file.

The mass is sent when every body has a material in MitCad, the material when all bodies have the
same one. Both follow the design on every upload until the item is released. EasyPDM's drawing title block is not
there yet.

In English, Polish and German. The same commands work in a terminal: `easypdm-mitcad help`.

## More

How it works and how to build it: [`docs/DEVELOPMENT.md`](docs/DEVELOPMENT.md). Problems and ideas:
[issues](https://github.com/pawelcel/EasyPDM-MitCad-Addon/issues). Security: [`SECURITY.md`](SECURITY.md).
Licence: [MIT](LICENSE). The other CAD programs: [EasyPDM](https://github.com/pawelcel/EasyPDM#works-with-your-cad).
