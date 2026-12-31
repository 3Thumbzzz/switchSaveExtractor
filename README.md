# Switch Save Extractor

A Windows app that reads the **emuMMC** on a custom-firmware Switch SD card and extracts game saves as **JKSV** backups, so you can restore them later with JKSV.

- Works with both **file-based** (`emuMMC/SD00/eMMC/00, 01…`) and **partition-based** (hekate `RAW1`) emuMMC, and with `rawnand.bin` images.
- Lists every save with game name, user, type, size and date, and lets you tick the ones to extract.
- Only ever **reads** the SD card. Nothing on it is modified.

## What you need

- Your console's **`prod.keys`**, dumped with Lockpick_RCM. The app looks for it in `SD:\switch\prod.keys`, next to the exe, and in `%USERPROFILE%\.switch\prod.keys`.
- For **partition-based** emuMMC: administrator rights (raw disk access). The app offers to restart elevated when it needs them.

## Usage

1. Put the SD card in your PC and start `SwitchSaveExtractor.exe`.
2. Pick the SD card and emuMMC (the active one from `emummc.ini` is selected) and check the keys path.
3. Click **Scan saves**.
4. Tick the saves you want. Use the filter box, *Select all*, or click a column header to sort.
5. Pick an output folder and click **Extract selected**.

Each save is written to:

```
<output>\JKSV\<Game Title>\<User> - YYYY-MM-DD_HH-MM-SS\
    ...save files...
    .nx_save_meta.bin
```

Folder names follow JKSV's own rules (`sanitize_string_for_path`):

- Characters JKSV can't use are removed and accented letters are simplified.
- Titles that still contain non-ASCII characters, such as Japanese names, fall back to the 16-digit title ID, just like JKSV.

`.nx_save_meta.bin` is the same metadata file JKSV writes itself.

Device, BCAT and Cache saves go under `Device`, `BCAT` and `Cache`, matching JKSV.

**Name language:** JKSV names folders using the console's language. If your Switch isn't set to American English, choose its language before extracting so the folder names match.

## Restoring with JKSV

1. Copy the `JKSV` folder to the root of the SD card, merging it with any existing one.
2. Launch the game at least once for that user, because JKSV can only restore into a save that already exists.
3. Open JKSV, pick the user and the game, select the backup and restore it.

## Building

Requires the .NET 8 SDK.

```
dotnet test
dotnet publish src/SwitchSaveExtractor -c Release -r win-x64 -o publish
```

This produces a single self-contained `publish\SwitchSaveExtractor.exe`.

## How it works

1. **Locate the emuMMC** (`Emummc/`):
   - `emummc.ini`, `eMMC\00` files and hekate's `raw_based` marker.
   - File-based emuMMC: the split files are joined into one stream.
   - Partition-based emuMMC: `\\.\PhysicalDriveN` is read at `sector + 0x4000`, checked against the GPT signature.
2. **Decrypt the NAND** (`Nand/`):
   - Parse the GPT.
   - Decrypt SYSTEM and USER with AES-XTS using BIS key 2 (LibHac).
   - Read them with a built-in read-only FAT32 reader that supports long file names.
3. **Find and parse the saves** (`Saves/`):
   - `USER:/save/*` holds the saves; each one's header has extra data with the title ID, user ID and type.
   - User nicknames come from system save `8000000000000010` (`profiles.dat`).
   - Game names come from control NCAs (NACP) on the NAND, and from `SD:/Nintendo/Contents`, using the SD seed from system save `8000000000000043`.
4. **Export** (`Export/`): the save file system is extracted with LibHac and written in JKSV's layout.

Not supported: cache storage and other saves stored on the SD card itself (`Nintendo/save`), and sysMMC.
