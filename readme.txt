==========================================================================================
  Daggerfall: Iliac Bay Allies  -  version 1.1
  Co-operative multiplayer for Daggerfall Unity 1.1.1
==========================================================================================

  By prwockle
  https://github.com/prwockle/DFU-Allies


------------------------------------------------------------------------------------------
 CONTENTS
------------------------------------------------------------------------------------------

  1. What this is
  2. Requirements
  3. Installing the game
  4. Strongly recommended mods
  5. Installing mods
  6. Changes to the original game files (ARENA2)
  7. Playing together
  8. Features
  9. Credits
 10. Licenses


------------------------------------------------------------------------------------------
 1. WHAT THIS IS
------------------------------------------------------------------------------------------

  A modified build of Daggerfall Unity that lets up to 8 players explore the Iliac Bay
  together: the same dungeons, enemies, loot, quests, doors and towns, with proximity voice
  chat. One player hosts; the others join over the local network or the internet.

  It is a standalone copy of the game. It keeps its own settings and saves, in
  %USERPROFILE%\AppData\LocalLow\prwockle\Daggerfall - Iliac Bay Allies\, and does not
  touch an existing Daggerfall Unity installation.


------------------------------------------------------------------------------------------
 2. REQUIREMENTS
------------------------------------------------------------------------------------------

  - Windows 64-bit.
  - The original Daggerfall game data (the DAGGER folder with ARENA2 inside). Daggerfall is
    free from Bethesda, and is also on Steam and GOG. The same files as for ordinary
    Daggerfall Unity: https://www.dfworkshop.net
  - Every player in a session needs the same version of this build (shown on the title
    screen; the game warns on joining if the host's differs) and the same set of shared
    mods (see section 5).
  - Internet play: the host must forward UDP port 7777 to their computer, or use a virtual
    LAN tool (ZeroTier, Radmin VPN, Hamachi...).


------------------------------------------------------------------------------------------
 3. INSTALLING THE GAME
------------------------------------------------------------------------------------------

  1. Extract the download to any folder.
  2. Run DFU Allies.exe. On first start it asks for your Daggerfall folder: pick the DAGGER folder
     (the one that contains ARENA2), exactly as with ordinary Daggerfall Unity.
  3. On first start the CO-OP MODS screen opens by itself and lists the mods this build
     supports. It can be reopened from the title screen (MODS) at any time.


------------------------------------------------------------------------------------------
 4. STRONGLY RECOMMENDED MODS
------------------------------------------------------------------------------------------

  The game runs without any mods, and none of these are included. But this build was made
  and played alongside the six below and has code written specially for each of them:
  without them, parts of the co-op experience are simply missing. If you install nothing
  else, install these. (How to install: section 5.)

  (S) shared: every player in the session needs it.    (P) personal: each player's choice.

  Retro-Frame (P)  -  the one to get first
    by DunnyOfPenwick  -  https://www.nexusmods.com/daggerfallunity/mods/586
    An old-style frame around the game view, with your portrait and a hotkey bar. The party
    interface was laid out around it:
      - The party status boxes are drawn larger and moved to sit next to its portrait.
      - Its name plate shows your first name in a readable colour, instead of a long name
        cut short.
      - As a familiar, the creature's portrait takes the place of your character's head.
      - The frame comes back when you are revived (by itself it switches off at death).
    It shows only in retro mode at 4:3, which this build has switched on by default.

  Daggerfall Enemy Expansion (S)
    by Kamer & Kab  -  https://www.nexusmods.com/daggerfallunity/mods/372
    Many new enemies. Familiars and skins draw on them:
      - The Boar familiar exists only with this mod.
      - Its human enemies (necromancer acolytes, bounty hunters, glaiviers and more) and its
        Lizard Warrior can be worn as skins, and barbarians and monks get looks of their own.
      - A player on horseback is shown as one of its mounted riders.
    DEX Enemy Toggler, a companion mod that comes with this build, switches off any of its
    enemies you would rather not meet. Human enemies from other mods are offered as skins
    in the same way.

  Locked Loot Containers (S)
    by Kirk.O  -  https://github.com/magicono43/DFU-Mod_Locked-Loot-Containers
    Replaces some loot piles with locked, sometimes trapped, chests. In co-op the chests are
    the same for every player in a dungeon, as the first player in finds them, and a chest
    one player opens or breaks is open for all. Made for v1.05 of the mod.

  Darker Dungeons (S)
    by Ralzar  -  https://www.nexusmods.com/daggerfallunity/mods/286
    Dark dungeons whose torches, candles and lamps can be doused, lit or taken. In co-op
    those lights are the same for everyone: the first player in decides how the dungeon
    starts, and every change after that is seen by all.

  Handheld Torches (S)
    by RedRoryOTheGlen  -  https://www.nexusmods.com/daggerfallunity/mods/780
    Torches and candles to hold, drop and throw. In co-op the light you carry shows on your
    character for the others, a dropped one lies there for everyone until someone picks it
    up, and a thrown one is seen in flight.

  First-Person-Lighting (P)
    by DunnyOfPenwick  -  https://www.nexusmods.com/daggerfallunity/mods/719
    Shades your hands and weapon by the light where you stand, and adds flares to throw. In
    co-op a thrown flare is seen by everyone as a moving light, and the faint light it gives
    you to feel your way in the dark does not give you away.

  The last three belong together. In this build dungeon humans see by light: they spot you
  in the light and lose you in the dark (section 8), so who carries the torch matters.

  Also made to work in co-op
  --------------------------
  Smaller hooks, but each of these has co-op code of its own as well:

    Kleptomania (S) ................ what one player steals is gone from the place for everyone
    Decorator (S) .................. furniture placed in a house is there for everyone
    Language Skills Overhaul (S) ... a creature one player talks down is calmed for everyone,
                                     and one won over in a parley can join its party
    Wandering NPCs (S) ............. travellers on the roads are seen by everyone nearby

  Links for these, and for every other supported mod, are in section 9.


------------------------------------------------------------------------------------------
 5. INSTALLING MODS
------------------------------------------------------------------------------------------

  No third-party mods are included. Download each one from its author (links in section 9)
  and install it as follows.

  Mod files (.dfmod)
  ------------------
  Extract each mod into its own folder inside:

      <game folder>\DFU Allies_Data\StreamingAssets\Mods\

  For example:  ...\StreamingAssets\Mods\Basic Roads\basicroads.dfmod

  Subfolders are searched automatically, so each mod can keep its own folder. Then open
  MODS on the title screen, switch the mods on, and press SAVE & RESTART. Load order is
  sorted automatically.

  Mods with loose files
  ---------------------
  These come as plain files that must be copied to specific places instead (overwrite when
  asked; keep a backup of anything you replace):

    Classes Redone ........................ CLASS00.CFG - CLASS17.CFG  ->  DAGGER\ARENA2\
    Classes Expanded ...................... CLASS18.CFG - CLASS34.CFG  ->  DAGGER\ARENA2\
                                            BIOG18T0.TXT - BIOG33T0.TXT  ->  StreamingAssets\BIOGs\
                                            plus its .dfmod             ->  StreamingAssets\Mods\
    Background Question And History Fixes . BIOG00T0.TXT - BIOG17T0.TXT  ->  StreamingAssets\BIOGs\
    Lively Cities ......................... LivelyCitiesFlatReplacements.json  ->  StreamingAssets\FlatReplacements\
    Famous Faces of the Iliac Bay ......... FFIBFlatReplacements.json  ->  StreamingAssets\FlatReplacements\
    Vanilla Friendly Spell Icons .......... VanillaFriendlyIcons.PNG and .txt  ->  StreamingAssets\SpellIcons\
    Vanilla Clothing Reworked ............. its texture files  ->  StreamingAssets\Textures\
    Dynamic Music ......................... its Sound\DynMusic folder  ->  StreamingAssets\Sound\
    Parallax Dungeon Doors ................ its ParallaxDungeonDoor folder  ->  StreamingAssets\Textures\
    Regional NPCs ......................... FlatReplacements files for your texture mods (_Vanilla, _DET, _RMB)
                                            ->  StreamingAssets\FlatReplacements\

  (StreamingAssets here is the folder inside DFU Allies_Data, as above.)

  Shared and personal mods
  ------------------------
  Mods that change the world, items, enemies or rules are SHARED: every player in a session
  must have them, at the same version. Mods that only change what one player sees or how they
  play are PERSONAL: each player may choose. The CO-OP MODS screen marks which is which.
  When joining a host whose shared mods differ, the game offers to match the host's set and
  restart. The host's settings for shared mods are applied to every player who joins.


------------------------------------------------------------------------------------------
 6. CHANGES TO THE ORIGINAL GAME FILES (ARENA2)
------------------------------------------------------------------------------------------

  Daggerfall: Iliac Bay Allies itself does not change any file in the DAGGER\ARENA2 folder.

  Only two of the supported mods do, and only if you install them:

    Classes Redone    - replaces CLASS00.CFG to CLASS17.CFG (the 18 original classes).
                        The mod includes backups of the originals.
    Classes Expanded  - adds CLASS18.CFG to CLASS34.CFG (new classes).

  The added classes are listed only while Classes Expanded itself is installed; without it
  its files stay in ARENA2 but the classes are not offered.

  To undo: restore the original CLASS00-CLASS17 files and delete CLASS18-CLASS34.

  Everyone in a session should use the same class files. A character keeps its class in its
  save, but the class list and the background questions come from these files.


------------------------------------------------------------------------------------------
 7. PLAYING TOGETHER
------------------------------------------------------------------------------------------

  Hosting:  start or load a game, open the pause menu (Esc), NETWORK, HOST.
  Joining:  pause menu, NETWORK, then click a game found on your network, or type the host's
            address and press JOIN.
  Or choose first: NETWORK SETTINGS on the title screen has the same HOST and JOIN. It notes
            your choice and starts the session as soon as you are in the world (after NEW
            CHARACTER, CO-OP LOAD or SAVE MANAGER).

  New characters begin in Purgatory, a room outside the world. Light the bonfire to choose
  where to start, alone or with the others still in the room.

  Leaving:  EXIT in the pause menu leaves the session and returns to the title menu with the
            world unloaded (the title menu's EXIT closes the game). Host or join again from
            there; voice chat starts fresh each time. After leaving, the next game you start or
            load asks about hosting and joining again.

  Lost host: if a player's connection to the host drops, their screen is held still and asks
            "You lost connection to the host. Wait for a reconnect?" YES keeps trying the
            host's address every few seconds and resumes the game when they are back (the host
            only has to host again; after a CO-OP LOAD they join the WAITING FOR THE PARTY
            window as usual). NO returns to the title menu, as EXIT does.

  Saving:   the host's CO-OP SAVE saves every player's game at the same moment. CO-OP LOAD
            on the title screen resumes a session: everyone loads, then everyone waits in the
            same WAITING FOR THE PARTY window (it lists who is ready) until the host presses
            CO-OP LOAD there, which starts everyone from the same moment. (PLAY ON AS IS
            leaves everyone as they are. A host who is still alone just presses BEGIN.)
            A familiar has no save of its own: a CO-OP LOAD puts it back where it was at the
            last CO-OP SAVE, as long as its game has stayed open since.

  Keys (co-op only):
    Activate on another player ..... Info: who they are and their condition
                                     Grab: heal them (needs Medical training)
                                     Steal: see their equipment and how heavy their purse is
    Activate on a downed player .... revive them
    Left Alt (hold) ................ free the mouse to hover over party status boxes
    \ (backslash) .................. vanity camera: look at your own character
    ] (right bracket) .............. over-the-shoulder view: tap for the camera behind your right
                                     shoulder (weapon shown as an icon bottom right; strikes, shots,
                                     spells and Activate go to what is under the ring in the
                                     middle of the screen); HOLD to flip the
                                     camera to your front and turn it freely with the mouse while
                                     you do not turn (let go and it comes home)
    , (comma) ...................... proximity text chat: type a line for those within 30 m
    . (period) ..................... whistle: everyone within 90 m (a football field) is told
                                     which way it came from
    F7 ............................. emergency unstick (closes every window and unpauses)
    B (default, rebindable) ........ push-to-talk, when switched on in VOICE SETTINGS


------------------------------------------------------------------------------------------
 8. FEATURES
------------------------------------------------------------------------------------------

  The shared world
    - Up to 8 players. Host or join from the pause menu; LAN games are found automatically.
    - Enemies are the same for everyone: each is run by one player's game (normally the
      nearest player's) and shown to the others, handing over as players move.
    - Shared loot: shop shelves, house containers, treasure piles and corpses hold the same
      items for everyone, and what one player takes is gone for all.
    - Doors open and close for everyone. Townspeople in the streets are the same people for
      every player. Weather and the clock follow the host.
    - Quests: when one player accepts a quest the others may take the very same quest, and
      progress made by any of them counts for all.
    - Dropped items, missiles in flight, spell effects and player sounds are shared.

  Together
    - Proximity voice chat: positional, muffled by walls, echoing in dungeons. Per-player
      volume and mute, push-to-talk, and you hear others even with your own mic off.
    - Party status boxes with each player's face, health, fatigue, magicka and weapon in hand.
    - Downed instead of dead: a fallen player can be revived by anyone. If nobody can, the
      party votes whether to go back to the last co-op save.
    - Shared rest: one player resting rests the whole party, with a party rest screen showing
      everyone's recovery. PARTY REST continues until everyone is healed.
    - Travel and rest are agreed by everyone; FOLLOW takes others along on a journey.
    - Players are solid: bump into them, stand on them. Arrows and spells stop on them
      harmlessly.
    - Wall tap: knock on a dungeon wall so nearby friends hear it (it echoes like a voice) and
      see where it came from.
    - Whistle and proximity text chat, for when a voice is not an option. Messages
      appear under the party boxes. When a companion is arrested you are told.
    - Co-op spells, granted by a character's primary skills: Heal Other, Detect Ally (a
      bright flare over every friend, through walls, with name and distance), Teleport To
      Ally and Teleport Ally (calls a friend to you, if they agree).
    - Leadership, a new 36th skill: a leader (a character with it as a primary skill, like
      the Merchant) keeps the stamina of everyone nearby trickling back, shown as an effect
      icon while it works. With several leaders only the best one counts.
    - The Merchant, a new class of leaders and traders. Leaders pay half the spell points
      for Thaumaturgy and Alteration spells.
    - A player under an Invisibility effect is drawn part see-through to the others.

  Looks
    - Choose an appearance (a skin) from the game's people and creatures, with colour tints
      and a size option. Crouching art for several skins. Mounted players show as riders
      (with Daggerfall Enemy Expansion).
    - Vanity camera to see your own character.
    - Over-the-shoulder view, as in Resident Evil 4: the camera sits behind your right shoulder,
      you see your character from behind in your chosen look, and the weapon you hold shows as
      an icon in the bottom right corner instead of in your hands.

  Familiars
    - Instead of making a character, play as a small creature that follows another player:
      the Imp or the Boar (with Daggerfall Enemy Expansion) from the small stone cube on the
      title screen, or the Ancestor from the big one.
      You name your creature. It can bash doors in with its attack, and APPEARANCE in its
      pause menu changes its colours (not its body).
    - The Ancestor can possess enemies, taking their body, stats, spells and weapons. Click
      a creature to take it; hold the click to leave it. It has the free spell Teleport To
      Exit, cannot drown, and can fast travel (at no cost and no time) when it follows no one.
    - FAMILIAR in the pause menu (GHOST for the Ancestor): set or clear who you follow, warp to them, and set a tether
      (CLOSE 10 m, FAR 50 m or NONE) that brings you back to them when you stray too far.

  CO-OP RULES (host's choice, from the pause menu)
    - Damage dealt, damage taken and gold found dials (x1.00 = the original game).
    - Follow the leader: NO / YES (answer the host's prompts automatically) / GLUED (also be
      pulled to wherever the host goes).
    - Permadeath: YES / NO (wait for help as long as it takes) / RESPAWN (drop everything and
      wake outside, weakened).

  World touches
    - Dungeon humans see by light: they spot you in the light, not in the dark, and wander
      when idle.
    - Town guards fight monsters that attack players.
    - Arrows that miss can sometimes be picked up again.
    - Rain and snow are lit by their surroundings instead of glowing at night.
    - No pause in menus: inventory, shops, map, settings and the Esc menu keep the world
      running for everyone.

  Interface
    - With Retro-Frame installed, the party boxes sit beside its portrait. Without it, your
      own portrait is drawn top left (in the side margin of the retro picture) next to the
      party boxes at the top middle.

  Companion mods (switch them on or off in the mod list)
    - Window Opacity: the Character and Inventory screens are half see-through (50% opaque),
      so the world shows through behind them. Only backgrounds and frames fade; the paperdoll,
      texts and items stay solid. The travel Map can be see-through too (off by default, as it
      is hard to read that way). Opacity and each screen are set in the mod settings.
    - Bottom Messages: message boxes sit at the bottom of the screen instead of the middle,
      so the world stays in view while you read. Also covers other mods' messages, such as
      Language Skills Overhaul's.
    - Race Map Picker: with Races Framework Redone, pick an Orc by clicking Orsinium and an
      Imperial by clicking the Imperial Province on the home province map.
    - DEX Enemy Toggler: see Daggerfall Enemy Expansion in section 4.
    - Over The Shoulder View, Lit Rain and Snow, Solid Ground, Helpful Guards, Dungeon Humans
      and Recoverable Arrows: this build already has each of these built in (see the lists
      above). They are also released as separate mods for plain Daggerfall Unity, and come
      along here so the whole set is in one download. Inside this build they notice it and
      step aside, so nothing is doubled. They have nothing to switch on or off for that:
      they find this build and leave it to the built-in version. Each has its own settings in
      the mod list for plain Daggerfall Unity.

  Mods
    - MODS screen: what is installed, what is supported, where to get the rest,
      automatic load order, matching the host's mods and the host's mod settings.
    - Co-op support for several mods, done from outside without changing them: Locked Loot
      Containers, Kleptomania, Decorator, Handheld Torches, Darker Dungeons,
      First-Person-Lighting, Language Skills Overhaul, Wandering NPCs, Retro-Frame and others.
      The ones this build leans on most are listed in section 4.


------------------------------------------------------------------------------------------
 9. CREDITS
------------------------------------------------------------------------------------------

  Daggerfall: Iliac Bay Allies
    Created by prwockle

    Art
      Interface art ........................ prwockle, using Daggerfall demo UI content
      Skin crouch frames ................... made with Gemini

    Special thanks
      Brandon & Danny, for helping with testing
      TanGuy, for paving the way and sparking inspiration
      The MΞGA-LIST community, for the encouragement

  Built on
    The Elder Scrolls II: Daggerfall ........ Bethesda Softworks
    Daggerfall Unity ......................... Gavin Clayton (Interkarma) and the Daggerfall
                                               Workshop contributors - https://www.dfworkshop.net
    Mirror (networking) ...................... vis2k, Paul and contributors; Unity Technologies
    UniVoice, UniMic, UnityOpus, BRW ......... Vatsal Ambastha (adrenak); UnityOpus also
                                               TyounanMOTI
    Opus audio codec ......................... Xiph.Org Foundation and contributors
    ParrelSync (development only) ............ Greg M, Ian and contributors

  Companion mods made for this project
    DEX Enemy Toggler, Race Map Picker,
    Window Opacity, Bottom Messages,
    Over The Shoulder View, Lit Rain and Snow,
    Solid Ground, Helpful Guards,
    Dungeon Humans, Recoverable Arrows ....... prwockle

  Supported mods, by their authors (not included - download from the links)
  N = https://www.nexusmods.com/daggerfallunity/mods/<number>    G = https://github.com/<path>

    Advanced Wilderness Encounters ............ Harbinger451 ..................... N 671
    Ambient Text .............................. Regnier .......................... N 303
    Aquatic Sprites ........................... Cliffworms ....................... N 276
    Archaeologists ............................ Hazelnut ......................... G ajrb/dfunity-mods
    Background Question And History Fixes ..... Harbinger451 ..................... N 436
    Basic Roads ............................... Hazelnut ......................... G ajrb/dfunity-mods
    Beautiful Cities of Daggerfall ............ carademono ....................... N 720
    Beautiful Cities - Archaeologists Patch ... carademono & Hazelnut ............ N 720
    Beautiful Villages of Daggerfall .......... carademono ....................... N 566
    Beautiful Villages - Archaeologists Patch . carademono & Hazelnut ............ N 566
    Better Ambience ........................... Joshua Steinhauer ................ N 139
    Bloodfall ................................. Kamer ............................ N 325
    Classes Expanded .......................... Harbinger451 ..................... N 462
    Classes Redone ............................ Harbinger451 ..................... N 446
    Climbing Overhaul ......................... demifiend000 ..................... N 1356
    Cloth Hats and Gloves ..................... Randy Lysandus ................... N 1264
    Combat Log ................................ RedRoryOTheGlen .................. N 881
    Convenient Quest Log ...................... Macadaynu, updated by Jagget ..... N 189
    Daggerfall Enemy Expansion ................ Kamer & Kab ...................... N 372
    Daggerfall Expanded Textures .............. Ninelan-Ruinar ................... N 307
    Daggerfall Harmony ........................ Sin of Pride ..................... N 1192
    Darker Dungeons ........................... Ralzar ........................... N 286
    Decorator ................................. Kaedius .......................... G KDS-KDS/Decorator
    DET Harvestable Crops ..................... TheLacus, Ninelan & carademono ... N 882
    DIEP - Rosy's Resources ................... RosyTheRascal, PRAEst76,
                                                BenGamey974 & AlexanderSig ....... N 1053
    Diverse Weapons ........................... RealAKP .......................... N 242
    Dramatic Deaths ........................... RedRoryOTheGlen .................. N 984
    Dual Wield ................................ GloomWOLF ........................ N 1521
    Dungeons of Daggerfall .................... Kamer and Diema .................. N 1272
    Dynamic Music ............................. numidium3rd ...................... N 425
    Dynamic Skies ............................. BadLuckBurt and carademono ....... N 376
    Dynamic Skies - Pixel Edition ............. carademono ....................... N 376
    Famous Faces of the Iliac Bay ............. Cliffworms ....................... N 229
    Field Alchemical Kit ...................... azimovhaas8 ...................... N 156
    Finding My Religion ....................... Cliffworms ....................... N 344
    First-Person-Lighting ..................... DunnyOfPenwick ................... N 719
    Fixed Desert Architecture ................. Cliffworms ....................... N 333
    Fixed Dungeon Exteriors ................... Cliffworms ....................... N 225
    Flat Replacer (NPC Flat Replacer) ......... numidium3rd ...................... N 549
    Guaranteed Ingredient Lootdrops ........... Kamer ............................ N 680
    Handheld Torches .......................... RedRoryOTheGlen .................. N 780
    Harvestable Crops ......................... TheLacus ......................... N 41
    Immersive Footsteps ....................... Kirk.O ........................... N 706
    Imperial Race ............................. WilhelmBlack ..................... N 841
    Improved Interior Lighting ................ ShortBeard ....................... N 144
    Kleptomania ............................... Kirk.O ........................... N 492
    Language Skills Overhaul .................. Macadaynu ........................ N 257
    Lively Cities ............................. Cliffworms ....................... N 239
    Location Loader ........................... KABoissonneault .................. G KABoissonneault/DFU-LocationLoader
    Locked Loot Containers .................... Kirk.O ........................... G magicono43/DFU-Mod_Locked-Loot-Containers
    Low Poly Skakmat .......................... Sam the Salmon ................... N 501
    Low Poly Trees ............................ SquidKamer ....................... N 380
    Map Hours ................................. Arshvir Goraya ................... N 796
    Masquerade Framework ...................... adamwasstolen .................... N 1491
    Masquerade Masks .......................... adamwasstolen .................... N 1491
    Meaner Monsters ........................... Ralzar ........................... N 69
    Monster University ........................ DunnyOfPenwick ................... N 728
    New Paintings ............................. PRAEst76 ......................... N 417
    Nine's Suthay-raht ........................ Ninelan .......................... N 278
    Orc Race Redone ........................... JohnDoom and Gilo, maintained
                                                by 13thsyndication ............... N 326
    Parallax Dungeon Doors .................... Excoriated ....................... N 988
    Physical Combat And Armor Overhaul ........ Kirk.O ........................... N 76
    Quest Actions Extension ................... Jagget ........................... N 677
    Quest Pack 1 .............................. Jehuty ........................... N 2
    Races Framework Redone .................... Miri R + John Doom ............... N 326
    Readied Spellcasting Hands ................ jefetienne ....................... N 91
    Real Grass ................................ Uncanny_Valley, TheLacus ......... N 20
    Regional NPCs ............................. WilhelmBlack ..................... N 668
    Retro-Frame ............................... DunnyOfPenwick ................... N 586
    RMB Resource Pack ......................... asset creators, maintained by
                                                carademono ....................... N 528
    Roleplay and Realism ...................... Hazelnut ......................... N 16
    Roleplay and Realism - Items .............. Hazelnut & Ralzar ................ N 61
    RUDEX - A Rebalanced MUDEX ................ Harbinger451 ..................... N 1210
    Scrollable Interaction Modes .............. Kirk.O ........................... N 505
    Shield Widget ............................. RedRoryOTheGlen .................. N 733
    Sneak and Crouch Combined ................. jefetienne ....................... N 140
    Spell Scrolls ............................. Samwise .......................... N 770
    SphincterVision Colors (Men / Women) ...... asphinctersayswhat ............... N 1054
    Tamriel Atelier (and its sprite packs) .... Mothsbee ......................... N 1291
    Transparent Windows ....................... Macadaynu ........................ N 302
    True Billboard Pitch ...................... ktim816 .......................... N 1203
    Unleveled Loot ............................ Ralzar ........................... N 135
    Usable Starting Equipment ................. Ralzar ........................... N 232
    Useful Console Commands ................... Kirk.O ........................... N 312
    Vanilla Clothing Reworked ................. Wulkos ........................... N 1384
    Vanilla Combat Event Handler .............. RedRoryOTheGlen .................. N 881
    Vanilla Friendly Spell Icons .............. Sam the Salmon ................... N 499
    Wandering NPCs ............................ L1nebecK ......................... N 1362
    Weapon Widget ............................. RedRoryOTheGlen .................. N 860
    Wilderness Overhaul ....................... Daniel87 & Macadaynu ............. N 390
    Windmills of Daggerfall ................... Kamer ............................ N 33
    World of Daggerfall ....................... carademono ....................... G drcarademono/world-of-daggerfall
    World of Daggerfall - Biomes .............. carademono and Kab the Bird Ranger G drcarademono/wod-biomes
    World of Daggerfall - Terrain ............. monobelisk, Freak2121,
                                                carademono & Ninelan ............. G drcarademono/wod-terrain

  Every mod above belongs to its author. Co-op support for them is done from the outside;
  none of their files are included in or changed by Daggerfall: Iliac Bay Allies.


------------------------------------------------------------------------------------------
 10. LICENSES
------------------------------------------------------------------------------------------

  Daggerfall: Iliac Bay Allies is a modified version of Daggerfall Unity, which is released under the MIT
  License, Copyright (c) 2009-2023 Daggerfall Workshop. See LICENSE.

  Daggerfall: Iliac Bay Allies's own code: MIT License (see LICENSE)

  The networking, voice and other libraries in this build belong to their authors; their
  copyright notices and licenses are in THIRD-PARTY-LICENSES.txt.

  The Elder Scrolls II: Daggerfall and its game data are the property of Bethesda Softworks
  and are not distributed with this project.
