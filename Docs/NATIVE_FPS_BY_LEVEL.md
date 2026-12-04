# Native FPS by level

December 3, 2026. The report has a current-PR FPS measurement for all 96 catalogued base-game and add-on level entries, plus the opening ship. Each of the 88 added entries used a separate, sequential run on tuned 0102. The table names the section measured in each run.

**All eleven routes in the initial suite have a qualifying result under their accepted targets.** Eight gameplay sections reached at least 58 native FPS on average and 57 FPS in every complete ten-second window. For the Sky Garden fly-in, Az-Tech Trail opening and opening ship, the accepted threshold is 55 native FPS on average over the full route, including the opening frame.

| Route with a 55 FPS average target | Native mean on the same retrained five-PR integration | Slowest 10 seconds |
| --- | ---: | ---: |
| Sky Garden, entire fly-in through landing | 55.44–55.65 | 54.6–54.8 |
| Az-Tech Trail, entry through the first jump and landing | 58.07 | 55.9 |
| Opening ship, first minute through the saucer | 59.60 | 58.7 |

Sky Garden’s standalone 0102 reference runs averaged 54.72 and 54.99 FPS. Its qualifying configuration uses the five separately credited renderer changes and the supplemental compiler profile. Across four standalone opening-ship boots, the longest frames ranged from 50 ms to 1.75 s. [Build instructions for the tested integration](../Source/kyty-pgo/README.md#supplemental-profile-for-the-five-pr-renderer)

**Read each cell as mean native FPS (slowest complete 10 seconds).** A range gives the observed spread across runs. Original gives the two-run mean and the lower rolling floor for the pre-PR control built on v1.2.33. Current PR gives the published reference-route results for tuned 0102 with the guest backing cache enabled. All use an i9-14900K, RTX 5080, Proton, a 60 FPS cap, DLSS Quality, and frame generation off. The launcher requested 4K fullscreen. The current configuration also uses early NGX initialization and the seven-directory asset archive. The later column identifies separate opt-in configurations. A cell containing `---` means there is no scored result for that route and configuration.

Fly-ins and the ship include the entire opening frame, even when it began before the start acknowledgement. On the original ship, the acknowledged two-run mean was 37.77 FPS and the same raw records give **37.35 FPS** when the entire opening frame is included. The current ordinary ship range covers its three cache-enabled boots. One additional cache-disabled comparison gave **58.51 (52.4)**. The original fly-in’s two opening frames fell entirely inside the acknowledged route. [Benchmarks and test settings](../ASTROHYBRID_BENCHMARKS.md#proton-gameplay-on-the-i9-14900k-and-rtx-5080)

## Scored routes

| Level | Measured section | Original FPS | Current PR FPS | Other tested configuration FPS |
| --- | --- | ---: | ---: | --- |
| Opening ship | First minute through the saucer | 37.35 (5.3) | 57.74–59.91 (48.0–59.5) | 59.60 (58.7), retrained integration |
| Sky Garden | Fly-in through landing | 39.70 (37.5) | 54.72–54.99 (53.8–54.2) | 55.44–55.65 (54.6–54.8), retrained integration |
| Sky Garden | Timed on-foot movement and four jumps | 44.83 (42.2) | 60.00 (59.9) | 60.00 (59.9), retrained integration |
| Sky Garden | Underwater coral to fish school | --- | 60.02 (59.9) | --- |
| Az-Tech Trail | Normal entry through first jump and landing | --- | 57.95–58.02 (55.8–56.0) | 58.35–58.39 (56.7–56.8), advance preparation |
| Creamy Canyon | Snowy trench to sprinkle-platform checkpoint | --- | 60.00 (59.9) | --- |
| Final Encore | Opening floor to raised gift shelf | --- | 59.42 (58.8) | --- |
| Turtles in Trash | Offshore shell to beach rock and football | --- | 59.95 (59.8) | --- |
| Dashing Dillo | Mounted landing on the rotating disk with depressed spikes | --- | 60.00 (59.9) | --- |
| Mighty Chewy | First main-arena minion wave | --- | 60.00 (59.9) | --- |
| Trapped in Time | Blue checkpoint to topmost rotating board | --- | 60.00 (59.9) | --- |

The retrained integration includes five separately credited renderer PRs. In its held-out Az-Tech run, the first jump measured **58.07 (55.9)** with the whole opening frame. The advance-preparation result in the table used the ordinary 0102 renderer and the supplemental list from PR #480 on a driver-warm seed. The Dillo numbers cover the pictured mounted landing. The reported continuous camera shake remains unresolved. [Integrated results](../ASTROHYBRID_BENCHMARKS.md#retraining-the-integrated-renderer) · [Az-Tech preparation results](../ASTROHYBRID_BENCHMARKS.md#az-tech-trail-on-first-play-after-shader-preparation) · [Dillo investigation](https://github.com/imnotsharingmyname/pcportastrobot/issues/402)

## All catalogued levels and sections

The installed catalogue has 80 base-game destinations or sections and 16 add-on courses. The opening ship is listed above and in the additional-scenes group below. Mini levels and void gateways each have their own row. Sky Garden has three rows for its fly-in, on-foot route and underwater section. The game runs three distinct finale phases through the same `final_stage` runtime marker. We verified its `final_shooting`, `boss_final` and `credit` stock save entries by their sublevel transitions and endpoint captures.

### Crash Site and unlocks

| Level or scene | Original FPS | Current PR FPS |
| --- | ---: | ---: |
| Crash Site — Normal entry to the desert plaza facing the console | --- | 59.11 (57.4) |
| Great Master Challenge — Normal entry to the four-symbol pad | --- | 58.64 (57.3) |

### Gorilla Nebula

| Level or scene | Original FPS | Current PR FPS |
| --- | ---: | ---: |
| Sky Garden — Fly-in through landing | 39.70 (37.5) | 54.72–54.99 (53.8–54.2) |
| Sky Garden — Timed on-foot movement and four jumps | 44.83 (42.2) | 60.00 (59.9) |
| Sky Garden — Underwater coral to fish school | --- | 60.02 (59.9) |
| Creamy Canyon — Snowy trench to sprinkle-platform checkpoint | --- | 60.00 (59.9) |
| Az-Tech Trail — Normal entry through first jump and landing | --- | 57.95–58.02 (55.8–56.0) |
| Construction Derby — Normal entry through two opening-pad jumps | --- | 58.19 (54.2) |
| Crumble Rumble 1 — Normal entry to the pad facing three yellow enemies | --- | 58.88 (55.9) |
| Retro Rampage 1 — Normal entry to the green approach between the flower rows | --- | 58.91 (57.6) |
| Rolling Star Sola — Normal entry to the yellow ring before mounting the armadillo | --- | 59.73 (58.9) |
| Mighty Chewy — First main-arena minion wave | --- | 60.00 (59.9) |
| Apes On The Loose — Normal entry to the checkered opening pad | --- | 56.10 (50.3) |

### Tentacle System

| Level or scene | Original FPS | Current PR FPS |
| --- | ---: | ---: |
| Go-Go Archipelago! — Normal entry to the beach below the pirate gate | --- | 48.18 (46.5) |
| Downsize Surprise — Normal entry to the pad facing the yellow clock tower | --- | 58.32 (53.9) |
| Trunk Of Funk — Normal entry to the muddy clearing below the stone wall | --- | 56.12 (50.5) |
| Wormy Passage — Normal entry to the opening cavern below the round gate | --- | 58.52 (54.7) |
| Crumble Rumble 2 — Normal entry to the pad facing the twin flames | --- | 57.71 (54.9) |
| Retro Rampage 2 — Normal entry to the yellow approach facing the green enemy | --- | 59.51 (58.2) |
| Lost Triangle Void — Normal entry to the green gateway’s first platform | --- | 59.38 (58.3) |
| Cut 'N Grind — Normal entry to the pad facing the fire-ring hazard | --- | 59.76 (59.0) |
| Pumpkin Peril — Normal entry to the pad beneath the pumpkin enemies | --- | 58.38 (56.1) |
| Dashing Dillo — Mounted landing on the rotating disk with depressed spikes | --- | 60.00 (59.9) |
| Fragile Frenzy — Normal entry to the pad facing the narrow floating slabs | --- | 58.50 (55.6) |
| Wako Tako — Normal entry to the water beside the red enemies’ beach | --- | 59.71 (58.9) |
| Bot Of War — Normal entry to the snowy courtyard facing the first stone ledges | --- | 59.26 (57.4) |

### Serpent Starway

| Level or scene | Original FPS | Current PR FPS |
| --- | ---: | ---: |
| Slo-Mo Casino — Normal entry to the gold platform outside the casino | --- | 59.50 (58.3) |
| Bathhouse Battle — Normal entry to the steaming pond beside the rubber duck | --- | 54.72 (51.5) |
| Free Big Brother! — Normal entry to the rain-soaked path facing the chained robot | --- | 58.59 (55.0) |
| Trapped in Time — Blue checkpoint to topmost rotating board | --- | 60.00 (59.9) |
| Crumble Rumble 3 — Normal entry to the pad facing the round combat platform | --- | 58.99 (56.3) |
| Retro Rampage 3 — Normal entry to the pink terrace below the blue chest | --- | 58.61 (56.4) |
| Rolling Star Luna — Normal entry to the nighttime ring before mounting the armadillo | --- | 59.70 (58.8) |
| Lost Circle Void — Normal entry to the red gateway’s first disk | --- | 59.83 (59.3) |
| Rolling Rampage — Normal entry to the pad facing the rollers and spiked ball | --- | 59.53 (58.9) |
| Swinging Sentries — Normal entry to the pad facing the swinging mace platforms | --- | 59.38 (57.7) |
| Magnetic Mayhem — Normal entry to the pad facing the spiked red disk | --- | 59.63 (59.0) |
| Ropeway Rally — Normal entry to the pad facing the red stepping disks | --- | 58.17 (55.5) |
| Lady Venomara — Normal entry to the chamber facing the stone steps | --- | 57.58 (52.5) |
| Dude Raiding — Normal entry to the jungle path beside the wrecked airplane | --- | 59.01 (56.4) |

### Camo Cosmos

| Level or scene | Original FPS | Current PR FPS |
| --- | ---: | ---: |
| Hieroglitch Pyramid — Normal entry to the sandy approach below the first terraces | --- | 59.02 (56.5) |
| Balloon Breeze — Normal entry to the garden path beneath the giant flowerpots | --- | 58.69 (56.3) |
| Bubbling Under — Normal entry to the penguin beach by the wooden ramp | --- | 59.18 (57.0) |
| Spooky Time — Normal entry to the rainy opening pad facing the cemetery gate | --- | 58.70 (55.2) |
| Crumble Rumble 4 — Normal entry to the starting circle facing the square arena | --- | 58.72 (55.8) |
| Retro Rampage 4 — Normal entry to the blue terrace below the recessed wall | --- | 59.56 (58.3) |
| Lost Square Void — Normal entry to the purple gateway’s rocky path | --- | 59.75 (59.0) |
| Follow The Light — Normal entry to the dark pad facing the blue light | --- | 58.37 (55.4) |
| Boing! Bonanza — Normal entry to the pad facing the spring platform | --- | 59.57 (59.1) |
| Vertical Velocity — Normal entry to the pad facing the vertical boost wall | --- | 59.30 (57.4) |
| Splashing Sprint — Normal entry to the pad facing the lava and rotating bars | --- | 59.67 (58.7) |
| Mecha Leon — Normal entry to the first tree-stump clearing | --- | 59.34 (57.6) |
| Going Loco — Normal entry to the meadow facing the yellow arch | --- | 59.48 (58.1) |

### Feather Cluster

| Level or scene | Original FPS | Current PR FPS |
| --- | ---: | ---: |
| Djinny Of The Lamp — Normal entry to the sandy plaza below the palace | --- | 56.40 (54.1) |
| Luna Sola — Normal entry to the daytime path filled with colored balls | --- | 58.03 (52.8) |
| Frozen Meal — Normal entry to the snowy boardwalk by the ice cliffs | --- | 57.86 (52.3) |
| Orbital Blitz — Normal entry to the yellow launch pad facing the rock platforms | --- | 55.33 (50.0) |
| Cannon Brawl — Normal entry to the rock path surrounded by lava | --- | 59.30 (57.7) |
| Crumble Rumble 5 — Normal entry to the starting circle facing the orange arena | --- | 58.96 (56.3) |
| Retro Rampage 5 — Normal entry to the purple terrace below the chest and dark door | --- | 59.68 (58.7) |
| Djinny's Revenge — Normal entry to the snowy path facing the giant lamp | --- | 59.98 (59.8) |
| Lost Cross Void — Normal entry to the blue gateway above its cross platforms | --- | 59.89 (59.5) |
| Slowdown Showdown — Normal entry to the pad facing the yellow enemy platform | --- | 59.29 (57.4) |
| Shocking Behavior — Normal entry to the pad facing the electric chains | --- | 59.81 (59.2) |
| To The Beat! — Normal entry to the pad facing the rhythm spikes | --- | 59.31 (57.5) |
| Birdy Barrage — Normal entry to the pad facing the glowing floor tiles | --- | 59.07 (57.4) |
| Falcon Mcfly — Normal entry to the ridge facing the raised platform | --- | 59.07 (56.7) |
| Machine Learning — Normal entry to the red grass below the rock steps | --- | 59.41 (57.8) |

### Lost Galaxy

| Level or scene | Original FPS | Current PR FPS |
| --- | ---: | ---: |
| Funky Fungi — Normal entry to the turquoise cavern floor | --- | 59.04 (57.2) |
| Fan Club — Normal entry to the fan platform facing the red bridge | --- | 59.09 (57.1) |
| Light Bulb Limbo — Normal entry to the dark garden before the light-bulb pickup | --- | 58.85 (56.6) |
| Boxel Bust-Up — Normal entry to the blue-tiled opening terrace | --- | 58.30 (56.6) |
| Furnace Fever — Normal entry to the rock shelf facing the volcano | --- | 58.74 (57.0) |
| Ghouls & Bots — Normal entry to the moonlit stone path between graves | --- | 58.44 (54.3) |
| Danger Dojo — Normal entry to the stepping stones before the red bridge | --- | 49.38 (48.3) |
| Rocket Pull Power! — Normal entry to the blue chest on the snowy lift | --- | 58.52 (55.0) |
| Turtles in Trash — Offshore shell to beach rock and football | --- | 59.95 (59.8) |
| High-Suction Hero — Normal entry to the red pad facing the hovering saucer | --- | 57.00 (49.1) |
| Final Encore — Opening floor to raised gift shelf | --- | 59.42 (58.8) |

### Finale / replay

| Level or scene | Original FPS | Current PR FPS |
| --- | ---: | ---: |
| PlaySquadron Go! — Shooting tutorial from ship entry to the four practice targets | --- | 59.67 (59.1) |
| Final Stage / shared finale file — Credits Clash replay entry to the path between the cheering bots | --- | 59.71 (59.0) |
| Space Bully Nebulax — Boss replay entry across the white deck to the saucer | --- | 59.92 (59.5) |

### Stellar Speedway

| Level or scene | Original FPS | Current PR FPS |
| --- | ---: | ---: |
| Building Speed — Normal entry to the starting line with the booster equipped | --- | 57.10 (49.3) |
| Let It Slide — Normal entry to the snowy starting line with the ice tool equipped | --- | 58.69 (55.2) |
| Spring-Loaded Run — Normal entry to the starting line with both spring gloves equipped | --- | 59.12 (56.8) |
| Helium Heights — Normal entry to the pink start disk below the floating islands | --- | 38.85 (37.7) |
| Rising Heat — Normal entry to the lava-side starting line with the monkey equipped | --- | 58.93 (57.6) |

### Holiday update

| Level or scene | Original FPS | Current PR FPS |
| --- | ---: | ---: |
| Winter Wonder — Normal entry to the plaza covered in sleigh bells | --- | 57.63 (53.2) |

### Vicious Void

| Level or scene | Original FPS | Current PR FPS |
| --- | ---: | ---: |
| Tick-Tock Shock — Normal entry to the red platform with the time-stopping tool equipped | --- | 59.31 (58.5) |
| Thrust or Bust — Normal entry to the grass path facing the hive wall | --- | 58.09 (53.9) |
| Cock-A-Doodle-Doom — Normal entry to the path before the spiked gate with the chicken equipped | --- | 58.31 (53.9) |
| Hard to Bear — Normal entry to the electrified corridor with the cymbal power-up | --- | 59.88 (59.4) |
| Armored Hardcore — Normal entry to the sandstone pier with the armor equipped | --- | 59.12 (56.8) |
| Twin-Frog Trouble — Normal entry to the ledge above the pink liquid with spring gloves equipped | --- | 58.99 (56.4) |
| Suck It Up — Normal entry to the mossy ledge facing the pipe wall | --- | 57.25 (54.4) |
| Handhold Havoc — Normal entry to the yellow path facing the stone egg | --- | 58.69 (55.2) |
| High Inflation — Normal entry to the blue pad beneath the moving blocks | --- | 59.05 (56.5) |
| Megamix Mastery — Normal entry to the dark pad facing the first stepping disks | --- | 59.10 (56.7) |

## Additional scenes in the installed catalogue

These 29 entries include the prologue, map, menus, dioramas and parts-building rooms.

| Level or scene | Original FPS | Current PR FPS |
| --- | ---: | ---: |
| Title | --- | --- |
| Opening ship — First minute through the saucer | 37.35 (5.3) | 57.74–59.91 (48.0–59.5) |
| World Map | --- | --- |
| Robot Builder | --- | --- |
| Interactive Credits | --- | --- |
| Non Interactive Credits | --- | --- |
| Ending Boss After Credit | --- | --- |
| Pause Menu (In Game) | --- | --- |
| Pause Menu (Hub) | --- | --- |
| Pause Menu (Simple) | --- | --- |
| Pause Menu (Cinematics) | --- | --- |
| PS Logo | --- | --- |
| Team Logo | --- | --- |
| Collectible Viewer | --- | --- |
| VIP Bots | --- | --- |
| Astro Skin | --- | --- |
| Controller Skin | --- | --- |
| Photo Mode UI | --- | --- |
| Blueprint UI | --- | --- |
| Camera Reset UI | --- | --- |
| Diorama 1 - Gatcha | --- | --- |
| Diorama 2 - Controller Ship Skin | --- | --- |
| Diorama 3 - Astro Skin | --- | --- |
| Diorama 4 - Zoo | --- | --- |
| G1 - Memory | --- | --- |
| G2 - SSD | --- | --- |
| G3 - GPU | --- | --- |
| G4 - Cooling | --- | --- |
| G5 - Plate | --- | --- |


## Earlier measurements on different hardware

Older Ryzen 5 5500 / RTX 5060 measurements provide context for four stage names. Creamy Canyon’s starting area ran at **43.1–44.3 FPS**, Turtles in Trash at **51.0–53.0 FPS**, and Final Encore’s starting room at **37.7–38.5 FPS** in uncapped 720p captures. Sky Garden’s dense underwater foliage ran at **29.5–31.6 FPS**. The older AnyPS5 backend also recorded **7.2 FPS** on a ship cutscene, **8.3–8.8 FPS** in the Crash Site desert and **8.8–10.0 FPS** across galaxy-map setups. Those captures used different routes or test conditions. The original column above uses only same-host, same-route controls. [Historical renderer benchmarks](../ASTROHYBRID_BENCHMARKS.md#historical-baselines-existing-valid-measurements) · [Earlier backend measurements](PERFORMANCE.md) · [Crash Site movement](../PROGRESS.md)
