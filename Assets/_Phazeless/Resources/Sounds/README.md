# Recorded sounds

Each kind of sound is made by `SoundSynth` unless recordings are here for it. To use recordings
for a kind, put them in a folder named after the kind:

    Resources/Sounds/BladeOnBlade/clang_01.wav
    Resources/Sounds/OnMail/hard_mail_hit.ogg

- Folder names are the `SoundKind` names: SwingLight, SwingMedium, SwingHeavy, BoneBlunt, BoneCut,
  BonePierce, FleshBlunt, FleshCut, FleshPierce, BladeOnBlade, OnShield, GuardBroken, Fall,
  SkeletonDeath, GhoulDeath, Footstep, PickUp, ItemDrop, Door, Wood, OnMail, OnPlate, OnPadding, Scrape.
- Every file in a folder is a variant. A name that begins with `light_`, `firm_`, `hard_` or `heavy_`
  is used only for blows of that force; other names for all forces. A kind with no recordings for
  some force keeps the made sound for that force.
- Nothing has to be prepared by hand. On import (`Scripts/Editor/SoundClipImport.cs`) a clip is set
  to Decompress On Load, mono, 44.1 kHz, PCM. When the game loads it (`SoundBank`,
  `SoundMix.Import`) it is trimmed of silence before and after, given the same fades as the made
  sounds, and set as loud as the made sound of its kind and force (the loudest 50 ms, RMS), never
  above the same peak.
- Every file must be named in `CREDITS.txt` (path, author, licence, source); a test fails otherwise.
