# Changelog

All notable changes to EasyPDM for MitCad are documented in this file.

## [27.1.3]

**In short:** an older design no longer replaces a newer one in EasyPDM, and the tray icon's menu can lock the open design's item.

Replace the program in the tray. The server needs no update.

### Added

- **Lock.** Lock / release lock in the tray icon's menu locks the item of the design open in MitCad for you, and releases the lock when it is yours. Somebody else's lock is named and left alone. On the command line: `easypdm-mitcad lock [FILE]`.

### Changed

- **The part a drawing shows is picked beforehand.** When a drawing is attached to an item, the item of the first model it shows is already chosen in the browser, and another one can be picked instead.

### Fixed

- **An older file no longer replaces a newer one.** Upload stops before anything is sent when somebody has uploaded a newer version of the design, or of a linked design it would send, since this computer last downloaded or uploaded it. The message names the file, who uploaded the newer one and when. Designs downloaded before this version are recognised after their next download or upload; a file brought from another computer may not be recognised.
- **A design sent as a candidate is kept when its item is downloaded.** Download replaced the file without a copy, as if it were already in the item.

## [27.1.2]

**In short:** send your own version of an item as a candidate, for the project's lead to pick from, keep one file name through all revisions, and upload drawings as items with a number of their own.

Replace the program in the tray. All three functions need EasyPDM 27.1.2; with an older server the add-on works as before.

### Added
- **Candidate.** With the new Candidate switch on in the tray icon's menu, Upload does not replace the item's file: your design, with its STEP, picture, 3D view, drawing PDF, mass, material and components, goes beside it as your candidate, and the project's lead picks in EasyPDM which one becomes valid. It works also while somebody else has the item locked or the item is released. Only the open design is sent, so its linked designs have to be in EasyPDM already. Needs EasyPDM 27.1.2.
- **One file name for the life of an item.** When EasyPDM is set to leave the revision out of the CAD file name (Settings → Numbering, from EasyPDM 27.1.2), the design of items created from then on is called `C0005.mitcad` in every revision, so assemblies need no repointing after a new one. STEP and PDF files keep the revision in their name. With an older EasyPDM nothing changes.
- **Drawings with a number of their own.** A design with a drawing and no bodies of its own, only linked designs, can be an item of the kind Drawing. With one linked design the browser asks one thing on the first upload: is it a new drawing, or does it belong to an existing item? With several, the form offers Drawing beside Assembly. The design and its PDF go there, and a drawing item is linked to the parts and assemblies it shows. Later uploads ask nothing and go to the same place; once a linked part has a new revision and you upload the drawing again with it, its "To be checked" mark goes away. Download brings a drawing together with the designs it shows. Needs EasyPDM 27.1.2.

## [26.12.31]

**In short:** uploading an assembly a second time sends its changed components again. Worth updating if you upload assemblies.

Update: quit the program (Quit in its icon's menu), unpack the new zip over the old one and start it again. If an assembly was uploaded more than once without restarting the program in between, upload it again afterwards, so that EasyPDM has the current files. The EasyPDM server stays as it is.

### Fixed
- **Uploading an assembly again sends its changed components.** The program remembered the components it had sent for as long as it ran, so a second upload of the assembly left them out, even when they had changed. With a subassembly inside, the second upload stopped with an error. Every upload now looks at each of them again.
- **Download takes the item's CAD file.** An ordinary attachment of the same revision, if it was a `.mitcad` file too, could be fetched instead of the item's own design. It is now taken only when the item has no CAD file. Of two CAD files of one revision, the newer one is fetched.

## [26.12.30]

**In short:** a part's material now goes to EasyPDM together with its mass.

Update: quit the program (Quit in its icon's menu), unpack the new zip over the old one and start it again. The EasyPDM server stays as it is. Tried with MitCad 0.99.0 on Linux.

### Added
- **The material of a part.** Until now only the mass was sent. The material now goes to the item's Material field on every upload while the item is in progress, replacing one picked by hand, as with the SolidWorks, FreeCAD and SolidCraft add-ons; a released item keeps its material until a new revision is started. A material EasyPDM does not know is added to its list. When the bodies of a part have several materials the field is left alone, and the log says so. MitCad gives new designs a default material (Preferences → Default material), and that one is sent too.

## [26.12.22]

**In short:** assemblies that link files of the same name from different folders can be uploaded.

Update: quit the program (Quit in its icon's menu), unpack the new zip over the old one and start it again. The EasyPDM server stays as it is.

### Fixed
- **Two parts with the same file name.** Uploading an assembly that links files of one name from different folders (`a/pin.mitcad` and `b/pin.mitcad`) stopped with an error. Each is now its own item, and the assembly's links and tree lead to the right one.

## [26.12.20]

**In short:** the first version: EasyPDM's Upload, Download and Report a problem for MitCad, from an icon in the system tray.

Needs MitCad 0.94 or later and an EasyPDM server from 26.12.1 (Report a problem: 26.12.18). If the server has a list of allowed file types, add `.mitcad` to it. Tried on Linux; Windows is built but not tried yet.

To start: unpack the zip for your system, start `easypdm-mitcad` and choose **Log in…** in its icon's menu. Step by step, with screenshots: [the wiki](https://github.com/pawelcel/EasyPDM-MitCad-Addon/wiki/Installation).

![MitCad with an assembly downloaded from EasyPDM, its components named after their EasyPDM files](https://raw.githubusercontent.com/wiki/pawelcel/EasyPDM-MitCad-Addon/images/mitcad-window.png)

### Added
- **The first version.** An icon in the system tray with Upload, Download, Report a problem, Folder and Log in for the design open in MitCad, in English, Polish and German, and the same commands in a terminal. Linked designs go as items of their own with the BOM; a new revision of a released item asks for its comment; a changed file is never overwritten by a download.
- **Components named as in EasyPDM.** In an uploaded or downloaded assembly MitCad's tree names each linked design after its EasyPDM file (`38(pin).C`, a second copy `38(pin).C (1)`), at every level, instead of the name it had on the computer it came from. A name given by hand stays.
- **Cancel in the browser.** The transfer panel's Cancel stops an upload or a download before its next file, and while the browser is waited for; what was sent stays.
