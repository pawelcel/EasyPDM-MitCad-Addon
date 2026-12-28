# Working on EasyPDM for MitCad

The EasyPDM server and web app live in [pawelcel/EasyPDM](https://github.com/pawelcel/EasyPDM), with their
own CLAUDE.md; the other CAD integrations in repositories of their own. How this one works, and the
MitCad traps found so far: `docs/DEVELOPMENT.md`.

- The person's own `.mitcad` file is written by MitCad alone. Change copies only.
- What the person reads goes through `Texts.T(en, pl, de)`, all three at once. Messages say what
  happened.
- MitCad releases every day or two: after a change, say which version it was tried with, and look at
  its release notes before blaming the code.
- Never open MitCad or this program on the user's desktop for a test. A virtual KWin with a private
  `XDG_RUNTIME_DIR` and `DISPLAY` unset holds both; never delete that folder afterwards, the document
  portal mounted in it shows the user's real files.
- Commit messages in English, explaining why. CHANGELOG entries on one line each. Versions are
  `YY.M.D`, a second release the same day takes the next date; a tag opens a draft release that the user
  publishes (`docs/DEVELOPMENT.md`, Releasing).
- On GitHub: [pawelcel/EasyPDM-MitCad-Addon](https://github.com/pawelcel/EasyPDM-MitCad-Addon), with
  its wiki. Wiki screenshots: English, dark theme, the demo server.
