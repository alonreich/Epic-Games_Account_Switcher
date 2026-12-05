# What's New in Epic Games Account Switcher

Release notes for every public version, newest first. Older versions are never removed from this page.
Download the latest version from the [Releases page](../../../releases/latest).

<!-- releases:start -->

## v3.1.3 - December 6, 2026

### Fixed
- Renaming or reordering accounts no longer undoes sign-in data saved by a switch at the same time.
- An account is no longer saved or switched with files missing when another program has them open; the app reports the problem instead.
- If the app stops in the middle of a switch, the saved account is put back at the next start instead of being lost.
- While Fortnite settings are being read, account changes wait with a message instead of interfering.
- Restoring a backup no longer replaces your own uploaded photos.
- Switching accounts no longer closes parts of other games that are running.
- Cancelling an update download now stops it right away.

## v3.1.2 - December 5, 2026

### New
- Settings now includes Compare Fortnite Settings: compare every account's Fortnite settings, see a report of what differs and fix them in the game.

### Fixed
- The frame around Epic Games Launcher no longer flickers.

## v3.1.1 - December 5, 2026

### Security
- A backup made by someone else can no longer make the app delete or read folders outside its own data.
- Every build of the app now checks that updates are signed by the project's own certificate.

### New
- The app can now start with Windows, hidden next to the clock (off unless you turn it on).
- The app now shows which account is really signed in, also when Epic Games Launcher opens after the app.
- The account you are signed in to now says "In use now" instead of when it was last used.
- In attached mode the app and Epic Games Launcher now move, minimize, hide and close together.
- You can now upload your own profile photos and choose how they fit the round frame before saving.
- 20 popular Fortnite outfits were added to the avatar collection.
- Epic Games Launcher now reopens at the same size and position for every account. You can turn this off in Settings.
- A saved account password can now be shown or copied, for when Epic Games asks you to sign in again.
- The window now has a maximize button, fits the screen when maximized and remembers that it was maximized.
- The app now follows Windows contrast themes.
- The app is now ready to be translated into other languages.
- You can now zoom with Ctrl and the plus, minus and zero keys.

### Improved
- Adding an account is now one button that offers the right next step.
- Settings now opens from the gear at the top right and also holds backup, restore and logs; labels are shorter.
- The app now runs on the latest .NET and starts faster. No separate .NET download is needed.
- Backups are now about 70 times smaller and take about a second instead of minutes. Old backups still restore.
- Saved accounts take much less disk space (about 1.4 GB down to about 60 MB for 9 accounts), and switching copies less.
- Clicking the account that is already active no longer restarts Epic Games Launcher.
- Settings, menus and dialogs now grow with the zoom you choose.
- Frame mode now stays put while you switch accounts instead of collapsing and wrapping again.

### Fixed
- If the PC or app stops during a restore, your accounts come back on the next start instead of disappearing.
- The settings file no longer grows a little every time the app starts.
- Update checks and download links now point to the project's real GitHub page.
- The app opens right away and picks up the signed-in account as soon as Epic Games Launcher is ready.
- Adding an account no longer fills in the email of a different account.
- Signing in to an account you already saved now asks before replacing it, and the previous account's sign-in is kept safe.
- The switcher now wraps around and releases the Epic Games Launcher almost instantly when it opens or closes.
- The app now checks every backup you make before saying it was saved.
- Restoring a backup no longer piles up duplicate copies of your avatars.
- Zooming in can no longer make the window content disappear in a small window.
- Maximizing the window no longer hides the bottom buttons behind the taskbar.
- The account form now shows its error messages clearly, keeps one size and asks before throwing away your changes.
- Arrow keys now move between accounts predictably, and screen readers announce accounts by name.
- Checkboxes and text fields now have a clearly visible outline.
- Long notes no longer stretch the account cards, and all cards have the same size.
- You can no longer create an empty backup by mistake.
- The notification area menu now tells you when it cannot switch yet.
- You can now copy the text of messages, for example a file location.
- Error messages now explain what to do in plain words, and VIEW LOGS opens the log file for you.
- The game settings add-on can be stopped with Ctrl+Alt+End, no longer leaves accounts switched when closed, and points out settings you still need to pick.
- Clearer, more consistent wording and buttons, keyboard shortcuts for edit and delete, and fixes for frame mode, high zoom and high contrast.

## v3.1.0 - October 24, 2026

### Improved
- Clearer, safer and more accessible app: confirmations before replacing accounts, plain-language messages, easier settings and account menus.

### Fixed
- If your saved account list gets damaged, the app now tells you, keeps a copy, and offers to restore a backup instead of starting empty.
- Cancelling "replace saved account" no longer closes Epic Games Launcher or shows an error, and save errors are easier to understand.
- Opening the app again while it runs in the notification area now brings its window back.
- Dialogs can be moved and always fit on the screen, also on small or high-scaling displays.
- Signing in to add an account no longer leaves sign-in data behind on your PC.
- If saving an account fails, what you typed is kept, and edits are only reported as saved when they really are.
- Adding an account when nobody is signed in to Epic now explains your options first.
- You now see a confirmation after switching accounts.
- The experimental frame mode now shows settings, update and save-account options.
- Account cards are tidier, and "last used" times stay current and follow your regional format.
- Frame mode now follows Epic Games Launcher instantly, moves together with it as one window, and opens and closes with a smooth fade.

## v3.0.0 - October 16, 2026

### Security
- Setup is hardened so other programs on your PC can no longer interfere with it while it runs with administrator rights.
- The app and installer are now digitally signed, and updates are only accepted when the signature matches.
- Each download now comes with a checksum so you can confirm the file is genuine.

### New
- The app now tells you when a new version is out and can update itself in one click, only when you choose to.
- Try the new experimental frame mode that wraps the switcher around the Epic Games Launcher with your accounts on both sides.
- Setup now waits for an account switch in progress to finish before closing the app.
- The app now shows its version number in the title bar.

### Improved
- Version numbers now follow the standard format, starting with 3.0.0.
- Updates are now all-or-nothing: if anything goes wrong, your previous version keeps working.
- Setup now warns you before replacing a newer version with an older one.
- Setup now double-checks its safety backup and will never delete your accounts if the backup failed without asking you first.
- Uninstalling no longer deletes your saved accounts unless you ask for it, and a backup is made first.
- Installing from a standard Windows account now keeps your accounts in your own profile.

### Fixed
- Fixed setup sometimes refusing to run with a "System Busy" message.

## v2026.08.05.1 - August 5, 2026

### New
- Sign in directly through a secure built-in login window to add accounts without opening the Epic Games Launcher.

### Improved
- Setup now shows clear, step-by-step progress while it installs.

### Removed
- The game settings comparison was removed because it was not reliable.

## v2026.08.04.1 - August 4, 2026

### New
- A notification now tells you when accounts share the same game settings.

### Fixed
- Fixed a crash when clicking dialog buttons several times quickly.

### Improved
- Clearer, easier-to-understand buttons and messages.

## v2026.08.03.1 - August 3, 2026

### New
- Setup automatically backs up your saved accounts when it detects an existing installation.

## v2026.08.03 - August 3, 2026

### New
- Compare Fortnite game settings between accounts.

## v2026.04.01.1310 - July 26, 2026

### New
- Encrypted backups of all your accounts, protected by a password or by your Windows account.
- Usage tracking: see when each account was last played and how often you switch to it.

### Improved
- Polished design with helpful empty screens, zoom controls and an optional system tray icon.
- The app log moved to a shared location so it is easier to find when asking for help.
