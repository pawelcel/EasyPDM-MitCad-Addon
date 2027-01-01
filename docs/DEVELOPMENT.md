# How it works

One .NET 10 program (`src/`), a tray icon drawn with Avalonia. Two ways into MitCad, both its own:

- **The open window**, through the local Model Context Protocol channel MitCad starts by itself
  (`mitcad-cli mcp --connect`, 127.0.0.1, a token only this user can read): which design is active,
  Save, and the item's number written into the design's properties (set `EasyPDM`: `ItemId`,
  `Number`, `Name`, `Revision`, `File`).
- **`mitcad-cli` on files**, without a window: `convert`, `export` (STEP, GLB), `export-drawing`, and a
  windowless MCP session for the picture and the mass.

`Design.cs` reads the `.mitcad` file itself (JSON) for the linked designs, and changes links and
properties only in copies on their way to or from the server. The person's own file is changed by
MitCad alone.

| File | |
|---|---|
| `Transfer.cs` | Upload, Download, Lock, Report a problem |
| `MitCad.cs` | finding MitCad, `mitcad-cli`, the MCP session |
| `Design.cs` | the design file: links, quantities, properties |
| `Tray.cs` | the icon, its menu, the questions |
| `Config.cs`, `Session.cs`, `Api.cs`, `Browser.cs` | settings, sign-in, the server, the browser |

Settings and the token: `~/.config/EasyPDM/mitcad.json` (`%APPDATA%\EasyPDM` on Windows). Log:
`~/.local/state/EasyPDM/mitcad.log` (`%LOCALAPPDATA%\EasyPDM`).

## MitCad traps

- In a MitCad project the geometry of imported and linked bodies is in `.mitcad/brep`, not in the
  file (format 3): the file alone does not open. It is sent as `convert --format v2` writes it.
- Links are followed only inside a project folder, so a downloaded assembly's folder becomes one
  (`project init --no-history`).
- MCP refuses to insert or list linked files and to write GLB; `mitcad-cli` does both.
- A linked assembly brings copies of its components into the file. Only the component with
  `link.path` counts; what is below it belongs to the linked file.
- `render` ray-traces (15 s); the MCP `model_render` takes 0.1 s.
- A MitCad dialog waiting for an answer refuses commands, in words meant for an AI assistant
  (`MitCadRefusal` says them anew).

## Building

```bash
dotnet build src -c Release -warnaserror
dotnet publish src -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none
```

`EASYPDM_MITCAD` points it at another MitCad. `--no-browser` prints addresses instead of opening them.

## Drawings of their own

Before anything is sent, `/api/items/cad-versions` is asked whether the design, or a linked design, was made from a version somebody has replaced since; if so, the upload is refused. `mitcad-files.json` keeps, by file, the SHA-256 of what EasyPDM has (`Sent`) and, after a candidate, of the version the candidate was made from (`Base`). A file without a record is let through.

A design with a drawing, linked designs and no bodies of its own is a drawing (`OnlyDrawing`), when `/api/config` says `drawingItems` (EasyPDM 27.1.2). It is sent with the role `drawing`, to a drawing item or beside the model of a part or an assembly under "<record> drawing"; a drawing item is then linked to what it shows (`shown-items`), and a link whose revision was drawn from is marked checked. Several linked designs open the form with `itemType=assembly,drawing`, as the file could be either.

## Tested

2026-12-20, MitCad 0.94.0 on Linux, against a test server: a three-level assembly uploaded (BOM
quantities, STEP, 3D view, picture, mass, drawing PDF), uploaded again, downloaded into an empty
folder and read by MitCad without errors; a changed file kept on download; a new revision with a
comment; a design saved under another name; upload and report from an open MitCad window; the tray
icon, its menu and the sign-in window; uploads from a real KDE Plasma desktop. **Not tried yet:**
Windows and macOS.

2026-12-30, MitCad 0.99.0 on Linux, without its window, against a test server: the material of a
part on a new item, after a change of material, over one picked by hand, and on a released item
without and with a new revision; the three-level assembly uploaded and downloaded again.

2027-01-01, MitCad 0.99.0 on Linux, without its window, against a test server: a drawing of one design
and of two as items of their own, one attached beside a part's model, each uploaded again; a drawing
downloaded with its part and sent back; the "to be checked" mark after a new revision of the part.

## Releasing

A `vYY.M.D` tag builds the Windows and Linux zips and opens a **draft** release with the tag's
section of `CHANGELOG.md` as its notes; publishing it stays manual. The tag must match `<Version>`
in `src/EasyPDM.MitCad.csproj`, or the workflow refuses.
