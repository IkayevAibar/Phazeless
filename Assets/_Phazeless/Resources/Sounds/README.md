# Recorded sounds

Each kind of sound is made by `SoundSynth`, unless recordings are here for it. A recording is used
in one of two ways:
- **recorded**: it stands for the kind alone;
- **layered**: it is the sharp, real part, laid on top of the made sound, which gives the weight and
  the body.

`bank.txt` lists the clips and how each is used. Each line has five fields:

    kind  file  force (light, firm, hard, heavy, or all)  recorded|layer  gain

## Where the clips come from

`Tools/sound-bank/cut_sounds.py` cuts them out of CC0 sound packs, following
`Tools/sound-bank/recipe.json`. It needs Python with numpy, and ffmpeg.

    python Tools/sound-bank/cut_sounds.py <folder with the unpacked packs>

The same packs give the same files. The script:
- finds the single blows in each recording;
- ranks them by how hard they were struck, by their level against the loudest blow of the same
  file, so that a light blow plays a light take and a hard blow a hard one;
- writes the chosen takes as 44.1 kHz mono WAV;
- writes `bank.txt` and `CREDITS.txt`.

## By hand

- Folder names are the `SoundKind` names: SwingLight, SwingMedium, SwingHeavy, BoneBlunt, BoneCut,
  BonePierce, FleshBlunt, FleshCut, FleshPierce, BladeOnBlade, OnShield, GuardBroken, Fall,
  SkeletonDeath, GhoulDeath, Footstep, PickUp, ItemDrop, Door, Wood, OnMail, OnPlate, OnPadding,
  Scrape.
- A clip put into a kind's folder and not listed in `bank.txt` is **recorded**.
  - It is used for every force, unless its name begins with `light_`, `firm_`, `hard_` or `heavy_`.
  - A force with no recordings keeps the made sound.
- Every variant is one of the clips, in turn.

## What happens to a clip

- **On import** (`Scripts/Editor/SoundClipImport.cs`): Decompress On Load, mono, 44.1 kHz, PCM.
- **On load** (`SoundBank`, `SoundMix.Combine`):
  - it is trimmed of silence before and after;
  - it gets the same fades as the made sounds;
  - it is put in the same stone room;
  - it peaks where the made sounds peak.
- **All clips of a kind** are then made as loud as its softest one, so the force of a blow is heard
  by how loud the game plays it and by what is in the take.

## Rules

- Every file must be named in `CREDITS.txt` (path, author, licence, source), or a test fails.
- Every file `bank.txt` lists must be in the build, or a test fails.
