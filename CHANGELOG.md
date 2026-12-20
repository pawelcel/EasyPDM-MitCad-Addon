# Changelog

All notable changes to EasyPDM for MitCad are documented in this file.

## [Unreleased]

### Added
- **The first version.** An icon in the system tray with Upload, Download, Report a problem, Folder and Log in for the design open in MitCad, in English, Polish and German, and the same commands in a terminal. Linked designs go as items of their own with the BOM; a new revision of a released item asks for its comment; a changed file is never overwritten by a download.
- **Components named as in EasyPDM.** In an uploaded or downloaded assembly MitCad's tree names each linked design after its EasyPDM file (`38(pin).C`, a second copy `38(pin).C (1)`), at every level, instead of the name it had on the computer it came from. A name given by hand stays.
- **Cancel in the browser.** The transfer panel's Cancel stops an upload or a download before its next file, and while the browser is waited for; what was sent stays.
