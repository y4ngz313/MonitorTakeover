# Monitor Takeover

![About Y4NGZ](https://raw.githubusercontent.com/y4ngz313/Y4NGZMedia/main/shared/about-y4ngz.png)

<p align="center"><a href="https://soundcloud.com/y4ngz"><img src="https://img.shields.io/badge/SoundCloud-FF5500?style=for-the-badge&amp;logo=soundcloud&amp;logoColor=white" alt="Y4NGZ on SoundCloud"></a>&nbsp;&nbsp;&nbsp;<a href="https://www.youtube.com/@marylandcollective3007"><img src="https://img.shields.io/badge/YouTube-FF0000?style=for-the-badge&amp;logo=youtube&amp;logoColor=white" alt="Y4NGZ on YouTube"></a>&nbsp;&nbsp;&nbsp;<a href="https://www.instagram.com/officialy4ngz/"><img src="https://img.shields.io/badge/Instagram-E4405F?style=for-the-badge&amp;logo=instagram&amp;logoColor=white" alt="Y4NGZ on Instagram"></a>&nbsp;&nbsp;&nbsp;<a href="https://x.com/TheKiddY4ngz"><img src="https://img.shields.io/badge/X-000000?style=for-the-badge&amp;logo=x&amp;logoColor=white" alt="Y4NGZ on X"></a></p>

I am **Y4NGZ**, an up and coming rapper out of NYC/Detroit. All of my mods are inspired by the music I write. I want to thank all of you in the Lethal Company Modding Community for your kind words and support of all of my music. Without you I would never have been able to accomplish my dream of becoming a full time musician. I will be touring across the global southern hemisphere in Summer 2027. Dates and cities TBA. If there is somewhere you want me to visit please contact me on my [Soundcloud](https://soundcloud.com/y4ngz).

## Generative AI usage

The entire code base of this mod was created with generative AI. Assets are  
free, licensed, paid for, or generated with AI tools. If you do not wish to play  
with AI-generated content, do not install this mod.

## ![Features](https://raw.githubusercontent.com/y4ngz313/Y4NGZMedia/main/shared/strip-features.png)

### What Monitor Takeover does

When the crew meets a quota, the ship monitors play a takeover broadcast with that quota's dialogue. A reward screen then lists what the quota unlocked and granted.

### The takeover

The takeover starts a few seconds after the ship next reaches orbit once a quota is met.

![Ship monitors taken over by the Company, with its dialogue typing out](https://raw.githubusercontent.com/y4ngz313/Y4NGZMedia/main/monitortakeover/takeover.webp)

The lights dim red and flash green while the game's alarm, a low drone and mumbled voices play. The HUD hides, the monitors show the takeover video or image, and the quota's dialogue types out in green at the bottom of the screen.

---

### Quota rewards

The reward screen shows on the large ship monitors after the takeover.

![Quota reward screen typing out unlocks, items and credits on the ship monitors](https://raw.githubusercontent.com/y4ngz313/Y4NGZMedia/main/monitortakeover/quota-rewards.webp)

A quota can unlock contracts, ship upgrade purchases, constellations, moons, suits, store items, or grant credits, ship fuel, and Y4NGZUpgrades tokens.

### Make it yours

Each `[Quota N]` section has a `Mode`. Write one of these four words exactly.

| Mode | What completing the quota does |
| --- | --- |
| `TakeoverAndRewards` (default) | The takeover plays. Rewards and unlocks apply, and the reward screen shows after the takeover. |
| `RewardsOnly` | No takeover. Rewards only.                                                                       |
| `TakeoverOnly` | The takeover plays with the quota's own dialogue and media. No rewards or unlocks from this quota. |
| `Nothing` | No takeover, rewards, unlocks or reward screen. |



To use your own video or image, put a PNG, JPG, JPEG or MP4 file in `BepInEx/config/Y4NGZCompany/MonitorTakeovers` (the media folder) and name it in `Media`. Or drop in `quota4.mp4` for quota 4 or `takeover.mp4` for every quota. A full YouTube link works too.  Set `Allow YouTube takeover videos` to `true` to use a YouTube link instead.

To replace the sounds, set `VoiceFiles` for the mumbled voices, `AlarmFile` for the game's alarm, or `Soundtrack` with `SoundtrackMode` for your own music. Each `[Quota N]` section can set its own.

<details><summary>All settings</summary>

The settings file is `BepInEx/config/com.y4ngz.company.monitortakeover.cfg`. The host's file decides the rewards, unlocks, `Mode`, dialogue and media pick.

#### `[General]`

| Setting | Default | What it does |
| --- | --- | --- |
| `Enabled` | `true` | `false` turns off the takeover and the reward screen. Quota rewards and unlocks still apply. |
| `Takeover Duration` | `11` | Seconds the monitors stay taken over, counted from when the dialogue starts. The dimming, the static and the lights returning add time. With `HoldForWholeVideo` on and your own video, the video's length replaces it. |
| `Orbit Delay` | `4` | Seconds to wait after the ship reaches orbit. The wait is at least 2 seconds, even at `0`. If the ship leaves orbit first, the takeover does not run. |
| `EnableQuotaProgression` | `true` | `false` turns off rewards, unlocks, `DeadlineDays`, `ForceRoute` and `Mode` for every quota. Every quota then plays the takeover. |
| `RetryPendingOptionalRewards` | `true` | Tries again to pay a reward that could not be paid yet, such as tokens, once the mod that pays it is available. |

#### `[Presentation]`

| Setting | Default | What it does |
| --- | --- | --- |
| `Typewriter Speed` | `0.026` | Seconds between typed characters of the dialogue. Lower is faster. Spaces and line breaks add no delay. |
| `Hide HUD` | `true` | Hides the HUD during the takeover. |
| `Dim Lights` | `true` | Dims the ship lights during the takeover, then flashes them green. `false` skips both. The alarm still plays. |
| `Light Dim Intensity` | `0.12` | 0 to 1. The fraction of its normal brightness each light fades to while dimming. |
| `Override Additional Monitors` | `true` | Also takes over extra screens found on the monitor wall. |
| `Additional Monitor Name Tokens` | blank | Comma-separated words. When set, only extra screens whose name or place in the ship's hierarchy contains one of them are taken over. The match ignores case. Blank takes over every extra screen. |
| `RandomizeDialogue` | `false` | Picks each takeover's dialogue from any quota whose `Mode` is not `Nothing` and whose dialogue is not blank. With no dialogue set, it picks among the built-in passages. Media and sounds still follow the completed quota. |
| `RandomizeWithoutReplacement` | `true` | With `RandomizeDialogue` on, uses every passage once before any repeats. |

#### `[Media]`

| Setting | Default | What it does |
| --- | --- | --- |
| `MediaForAllQuotas` | blank | A video, image or full YouTube link shown by every quota that has no media of its own. Blank uses `takeover.mp4` from the media folder when it exists, then the built-in video. |
| `LoopVideo` | `true` | Restarts your video when it ends before the takeover does. |
| `PlayVideoSound` | `false` | Plays the sound of your own video. The built-in video never plays its own sound. A playing soundtrack mutes it. |
| `HoldForWholeVideo` | `false` | Holds the monitors for the length of your own video instead of `Takeover Duration` seconds, at most 30 minutes. |
| `MediaPerMonitor` | blank | Up to 6 files and full YouTube links, separated by semicolons, one per monitor. Blank, or fewer than two usable entries on a PC, shows one shared video. |
| `MaxVideosAtOnce` | `3` | 1 to 6. How many videos play at once when `MediaPerMonitor` lists several. |
| `Allow YouTube takeover videos` | `true` | `false` stops this PC from downloading or running anything for YouTube links. A YouTube link then shows the built-in video and a soundtrack link plays nothing. Each player sets it for their own PC. |

A quota takes the first of these that is set: its own `Media`, `quotaN.mp4` in the media folder, `MediaForAllQuotas`, `takeover.mp4` in the media folder, then the built-in video. A setting that is filled in wins even when its file is missing. The quota's own `Media` and `quotaN.mp4` apply only to quotas 1 to 9 whose `Mode` is not `Nothing`. The host picks the media when the quota is met. A new `quotaN.mp4` or `takeover.mp4` is used from the next quota, while a file that a setting already names can be added until the takeover starts. A YouTube link that is not downloaded yet shows the built-in video.

#### `[Audio]`

| Setting | Default | What it does |
| --- | --- | --- |
| `VoiceVolume` | `0.6` | 0 to 1. Volume of the mumbled voices. |
| `VoiceFiles` | blank | Your own voice clips in place of the mumbled voices: comma-separated file names, up to 12. |
| `AlarmFile` | blank | One file that replaces the game's alarm. |
| `Soundtrack` | blank | One file or full YouTube link played during the takeover. Plays only when `SoundtrackMode` is `Mix` or `Replace`. |
| `SoundtrackMode` | `Off` | `Off` plays none, `Mix` plays it over the built-in sounds, `Replace` silences the power-down sound, alarm, drone and voices. |
| `SoundtrackVolume` | `0.8` | 0 to 1. Volume of the soundtrack. |

Sound files are MP3, WAV or OGG files in the media folder, up to 32 MiB each. A player whose copy of a file is missing or different skips it: the game's alarm plays in place of a missing alarm file, and the built-in voices play when no voice file can be used. The host checks sound files again when the takeover starts.

#### `[Rewards Ceremony]`

| Setting | Default | What it does |
| --- | --- | --- |
| `EnableUnlockAnnouncement` | `true` | Shows the reward screen. `false` shows none. |
| `UnlockAnnouncementSeconds` | `4.5` | 2 to 15. Seconds the reward screen stays. With `RewardsCeremonyEnabled` on, the count starts when the typing ends. |
| `AnnounceOnBothMonitors` | `false` | Also shows the reward screen on the right large monitor. |
| `RewardsCeremonyEnabled` | `true` | Types each line out with a tick. `false` shows the lines one after another without typing. |
| `CeremonyMirrorBothMonitors` | `true` | With `RewardsCeremonyEnabled` on, also shows the reward screen on the right large monitor. |
| `CeremonyTypewriterSecondsPerChar` | `0.03` | 0.005 to 0.2. Seconds per typed character on the reward screen. |
| `CeremonyLineConfirmSting` | `true` | Plays a confirm sound as each line finishes typing. |
| `CeremonyRestoreStatic` | `true` | With `RewardsCeremonyEnabled` on, ends the reward screen with a static burst. |

#### `[Quota 1]` to `[Quota 9]`

| Setting | Default | What it does |
| --- | --- | --- |
| `Mode` | `TakeoverAndRewards` | `TakeoverAndRewards`, `RewardsOnly`, `TakeoverOnly` or `Nothing`. What the quota does. |
| `Name` | blank | The reward screen title, shown in capitals over `QUOTA N · NEW AUTHORIZATIONS`. Blank shows `QUOTA N` over `NEW AUTHORIZATIONS`. A long name shrinks to fit, then ends in an ellipsis. |
| `Dialogue` | blank | The takeover's dialogue. `\n` is a line break. Blank uses a built-in passage. |
| `DialogueFile` | blank | A UTF-8 `.txt` file in the media folder, at most 64 KB. Wins over `Dialogue` when it can be read. |
| `Media` | blank | A video, image or full YouTube link for this quota. Blank uses `quotaN.mp4` from the media folder when it exists, then `MediaForAllQuotas`. |
| `UnlockContracts` | blank | Comma-separated contract IDs that unlock at this quota. |
| `UnlockShipUpgradePurchases` | blank | Comma-separated ship upgrade IDs, such as `WiderShip`, that can be bought from this quota. |
| `UnlockConstellations` | blank | Comma-separated constellation names that unlock at this quota. |
| `UnlockMoons` | blank | Comma-separated moon names that cannot be routed to until this quota. |
| `UnlockSuits` | blank | Comma-separated suit names that are locked until this quota. |
| `UnlockStoreItems` | blank | Comma-separated store item names that cannot be bought until this quota. |
| `GrantTokensPerPlayer` | `0` | 0 to 1000. Y4NGZUpgrades tokens given once to each player. |
| `GrantGroupCredits` | `100` | 0 to 100000. Group credits given once when the quota completes. |
| `GrantShipFuel` | `0` | 0 to 1000. Ship fuel given once. |
| `DeadlineDays` | `0` | 0 to 14. Days the crew gets for this quota. `0` keeps the game's own deadline. Quota 1's value applies on a new save and after the crew is fired. A later quota's value applies when the quota before it completes. |
| `ForceRoute` | blank | A moon name. The ship can route only to that moon until the crew has landed there once. The route locks as soon as this quota's reward screen is sent, even when the screen is off or has nothing to show. |
| `GrantItems` | blank | Items placed in the ship on the next landing. The format is shown under this table. |
| `GrantShipUpgrade` | blank | Ship upgrade IDs, such as `WiderShip`, given free, one level each, written `Name;Name`. |
| `AlarmFile` | blank | This quota's own alarm file. Blank, or a file the host cannot use, uses `AlarmFile` from `[Audio]`. |
| `VoiceFiles` | blank | This quota's own voice clips. Blank, or a list with no file the host can use, uses `VoiceFiles` from `[Audio]`. |
| `Soundtrack` | blank | This quota's own soundtrack. Blank, or a file the host cannot use, uses `Soundtrack` from `[Audio]`. |

`GrantItems` is written `Name|count;Name|count`. A name with no count gives 1, and the count is 1 to 20.

Unlocks, grants, `DeadlineDays` and `ForceRoute` apply only when `Mode` is `TakeoverAndRewards` or `RewardsOnly`. `Dialogue`, `DialogueFile`, `Media`, `AlarmFile`, `VoiceFiles` and `Soundtrack` count only when `Mode` is not `Nothing`.

#### `[Quotas 10 And Later]`

| Setting | Default | What it does |
| --- | --- | --- |
| `GrantTokensPerPlayer` | `0` | 0 to 1000. Y4NGZUpgrades tokens given once to each player for each completed quota from 10 on. |
| `GrantGroupCredits` | `100` | 0 to 100000. Group credits given once for each completed quota from 10 on. |
| `GrantShipFuel` | `0` | 0 to 1000. Ship fuel given once for each completed quota from 10 on. |
| `GrantItems` | blank | Items placed in the ship on the next landing after each completed quota from 10 on, written like `GrantItems` above. |
| `GrantShipUpgrade` | blank | Ship upgrade IDs given free, one level each, for each completed quota from 10 on, written `Name;Name`. |

This section has no `Mode`, dialogue, media or deadline. A changed value applies to every quota not yet paid. With `EnableQuotaProgression` set to `false`, nothing is paid.

</details>

## ![Compatibility](https://raw.githubusercontent.com/y4ngz313/Y4NGZMedia/main/shared/strip-compatibility.png)

| Mod | With Monitor Takeover |
| --- | --- |
| **Contracted** | `UnlockContracts` sets the quota at which a contract starts to roll, and the reward screen lists it. |
| **ShipSystems** | Pays `GrantShipFuel` and `GrantShipUpgrade`; without ShipSystems those grants wait unpaid and are not listed. Its terminal keeps `UnlockShipUpgradePurchases` upgrades and `UnlockConstellations` constellations locked until their quota. |
| **Y4NGZUpgrades** | Pays `GrantTokensPerPlayer`; without Y4NGZUpgrades tokens wait unpaid and are not listed. Its Player Menu shows the quota in progress, its name and what completing it unlocks and grants. |
| **GeneralImprovements** | With its Better Monitors option on, the takeover covers the whole Better Monitors wall and the reward screen uses its screens. |
| **OpenBodyCams** | The body cam is switched off during the takeover and back on when it ends. |
| **Mods that cancel the quota rollover** | When the count of fulfilled quotas does not go up, no takeover plays and nothing is paid. |
| **Y4NGZUI** | Adds a "During takeover" switch to its Hide HUD settings, which sets `Hide HUD` here. |

## ![Bugs](https://raw.githubusercontent.com/y4ngz313/Y4NGZMedia/main/shared/strip-bugs.png)

Report bugs at https://github.com/y4ngz313/MonitorTakeover/issues.

## ![More music by Y4NGZ](https://raw.githubusercontent.com/y4ngz313/Y4NGZMedia/main/shared/strip-more-music.png)

- **[From the cut](https://soundcloud.com/ethan-aa/from-the-cut)**: this one sat on a hard drive for a year before i let anybody hear it.
- **[Blacked Out in the Lambo v2](https://soundcloud.com/y4ngz/blacked-out-in-the-lambo-v2)**: v1 was bad. we don't talk about v1.
- **[SHIBA](https://soundcloud.com/ea-bundy/shiba)**: named after a dog i don't own. yet.
