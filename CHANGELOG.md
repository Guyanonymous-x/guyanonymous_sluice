# Changelog

## v1.2 (2026-12-28)

- New: a **Block** tick box cuts an app off from the network completely, both ways, while Sluice is running.
- Traffic from the shared Edge WebView2 component now counts as the app that uses it, so limits and blocks reach it.
- Clicking **Cap** on an app with no saved limit now says what to do.
- The master button reads **Rules are ON / OFF**, as it covers limits and blocks.

## v1.1 (2026-12-28)

- The X button now tucks Sluice into the icon by the clock, with caps still on, instead of closing it. To quit and release the caps, right-click the icon and choose **Exit**.
- New: `Sluice.exe --exit` asks the running copy to quit, for scripts and updates.
- Fixed: the **Cap** tick box now answers to the mouse only, so a space typed as the window opens cannot lift a cap.
- Starting with Windows no longer flashes the window first. Starting Sluice yourself shows the window as before.

## v1.0 (2026-12-28)

- First release: separate download and upload caps per app, on and off per rule and all at once, saved rules, a live view of the apps using the network, and a per-app usage report with CSV export. Closing Sluice releases every cap. Minimises to the icon by the clock and can start with Windows. Uses the Windows Packet Filter driver 3.6.2.
