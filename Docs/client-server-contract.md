# FFOneUnity / RustyFusion contract

Audit: 2026-11-14. This is a source-backed starting contract, not a claim of complete gameplay parity. Paths below are relative to `D:/CodexProject/FusionFallProject` unless they start with `Assets/` (FFOneUnity).

## Product boundary

FFOneUnity is the production Unity client. RustyFusion is the production server. FFOneClient is the previous Rust/Bevy client and a source of accepted identities, behavior, regression tests and engineering implementations. The local OpenFusion checkout is a legacy reference, not the destination for new server features.

Support one FFOne / Retrobution 0104 protocol and preserve local extensions. The production implementations live in RustyFusion and FFOneUnity. RustyFusion owns the server-side table validators in its checkout.

## Shared gameplay tables

RustyFusion pins the authoritative `tabledata` revision as a Git submodule. Live placements, drops and eggs come from the server. Unity ships an editable native publication of XDT for presentation and gameplay lookups. Its publication metadata has a separate lifecycle.

After changing the server's XDT, run `python Tools/Validation/check_tabledata.py` from FFOneUnity. The check compares the entire gameplay payload and reports the two SHA-256 hashes and any divergent sections. The metadata check accepts additional Unity-only direct `ffone/<32 hex digits>` prefab routes with unique logical names in `native_asset_routes.m_pCharacterModelData`. It reports their count and flags other metadata differences as `unexpected_difference`. Inspect a disagreement before publishing. Use the existing `FFOne.Editor.InstanceRoutesPublication.Publish` editor command for a reviewed publication. It checks asset identity and preserves authored direct model routes. Keep the source and native document in sync and preserve the asset GUID. Use a reviewed overlay for any intended gameplay divergence and record its scope here before accepting it.

The 2026-11-21 check against tabledata `f3285f1` found the same gameplay values in server XDT, the Unity source JSON and the serialized Unity document. Unity carries its own model routes under `_ffone`.

The accepted Nano landing samples are stored in `tabledata/unstable_landings.json`. Review and publish that file with the server tabledata revision.

## Wire format

Source owners: `Assets/Runtime/Network/Protocol0104.cs`, `FrameConnection.cs`; `RustyFusion/src/net/{mod,crypto,ffconnection,packet}.rs`; `FFOneClient/crates/ffone-protocol` and `ffone-net`.

| Property | Inspected contract |
| --- | --- |
| Transport | TCP; four-byte little-endian plaintext body length |
| Body | Encrypted four-byte packet ID followed by payload; 4..4096 bytes including ID |
| ID mask | `0xff000fff`; bits 12..23 carry a 12-bit Fletcher-style payload checksum |
| Client sequence | Outgoing sequence XORs checksum flags; preserve socket writer ordering |
| Initial key | `0x51217e5472243e62`; legacy XOR and byte-swap transform |
| Derived FE key | `0x3989a24fb8c56068` in accepted vectors |
| Login request | 468-byte payload; password and cookie formats have different field encodings |
| Roster character | 204-byte payload, guide ID (1–5) in byte 1 between slot and level, account-owned 64-bit UID, signed coordinates, appearance and equipment |
| World entry | 2700-byte payload containing 2688-byte load data; selected UID must match |
| Names | UTF-16LE fixed fields; cookie fields use byte buffers |

Validation is asymmetric in the inspected code. Unity validates server frame checksum, size, truncation and trailing data. RustyFusion `FFConnection::read_next_packet` strips inbound checksum/sequence bits before decoding the ID; it does not validate their value in that path. Do not describe this as symmetric checksum validation or change it as part of infrastructure setup.

The historical generated wire mirror has 2552/2564-byte load/entry layouts. Active accepted codecs use 2688/2700. Generated declarations are evidence, not permission to replace active codecs. Preserve explicit field packing, counts and signedness; compare both active implementations before any wire change.

## Session and error ownership

`FusionClient.cs` owns login, shard and retiring-shard connections, world entry and return. `FrameConnection.cs` maintains exactly one reader and serialized writer per socket. One pending transaction owns its expected reply set. Timeout/cancellation closes the socket so a late response cannot complete a subsequent transaction. Heartbeats are handled during handshake and pumping. Shard generation filters discard stale ingress.

Character flow is authenticated login -> roster -> name check/save -> appearance create -> character/shard selection -> shard handshake -> world snapshot -> loading completion. Creation requires the account-owned UID from successful name save. An unfinished appearance entry is distinct from a completed character. The retained login connection supports return-to-roster. Test actual reconnection and rehydration; socket fields existing in code are not recovery acceptance.

For an administrator account (level 50 or lower), byte 3 of the 84-byte
login success is 1, enabling the privilege choice before a new character's
intro. A zero byte keeps ordinary creation unchanged. In the 68-byte
SAVE_CHAR_NAME request, bit 6 of the slot byte requests player-only access.
The server checks the account, validates the unflagged slot (1–4), returns
the unflagged slot and stores the restriction with the reserved UID in
Players.PlayerOnly. Invalid requests receive SAVE_CHAR_NAME_FAIL. Resuming
appearance keeps the stored choice. Existing characters and unflagged
requests inherit the current account level. A restricted character enters
the shard at level 99. In-world permissions use the shard's iUserLevel.

Server-side state determines inventory, currency, rewards, Nano ownership/stamina/tuning and mission progress. UI submits typed intent and applies accepted post-state. Preserve failure replies, transaction correlation, timeouts and disconnect behavior; never infer success from a packet send.

## Subsystem owners and integration gates

| Area | RustyFusion owner | FFOneUnity owner | Required behavioral gate |
| --- | --- | --- | --- |
| Characters | `src/server/login/login.rs`, `src/state/login.rs` | `FusionClient.Characters.cs`, `LoginServer.cs` | Name-save/create/delete/select, unfinished roster, account UID authorization |
| NPC/services | `src/server/shard/npc.rs`, `src/barber.rs`, `src/tabledata.rs` | `ProtocolWorld.cs`, `FusionClient.Services.cs`, `WorldEntitySession.cs` | Accepted type and placement identity; service outcome and prerequisite checks |
| Nano | `src/server/shard/nano.rs`, `src/nano.rs` | `ProtocolGameplay.cs`, `ProtocolNanoSkill.cs` | Ownership, active state, tuning row/skill identity, stamina and cost |
| Progression/quests | `src/mission.rs`, `src/mission_stage.rs`, `src/server/shard/mission.rs` | `FusionClient.Missions.cs` and gameplay state | Task transitions, prerequisites, costs, rewards, exactly-once completion |
| Inventory/vendor/bank | `src/item.rs`, `src/entity/player/inventory_actions.rs`, `src/server/shard/item.rs` | `ProtocolInventory.cs`, `FusionClient.Inventory.cs` | Equipment 9/inventory 50/bank 200 slot boundaries; authoritative post-state |
| Trade/mail/social | `src/server/shard/{trade,email,buddy,group}.rs`, `src/trade.rs` | `FusionClient.Trade.cs`, `FusionClient.Social.cs`, family codecs | Both-party confirmation, replay/cancellation, malformed bodies |
| Travel/instances | `src/server/shard/transport.rs`, `npc.rs`, `src/instance_route_tests.rs` | `ProtocolTravel.cs`, world session and scene loading | Destination identity, cost/item/task gates, loaded-scene admission |
| Persistence | `src/database/{mod,sqlite,postgresql}.rs` | Session rehydration and visible UI state | Save/reopen isolated DB, retained identities, rejoin and authoritative snapshot |

Nano acquisition is not synonymous with level advancement. Growth missions may change level and charge Fusion Matter; ordinary quest/item/GM awards may require a level while preserving it. Never infer level from Nano ID, globally suppress Nano level-ups or rewrite saved ownership to match a different model.

## Changes spanning both sides

Inspect both codecs, dispatch and state reducers together. Check compatibility, retained identities, test fixtures and rollback before changing packet semantics.

Use isolated accounts, distinct local ports and a disposable database under ignored `target/` for mutating tests. The existing `RustyFusion/src/database/native_stage_persistence_tests.rs` uses UUID-named SQLite files under `target/mission-stage-tests`. Do not launch ordinary `cargo dev` against the user's current configuration as a smoke test: it may open the live database.

## Reproducible verification

From `RustyFusion`:

```powershell
cargo test --locked --offline --lib net::
```

Executed 2026-11-14: exit 0, **6 passed, 0 failed, 228 filtered out**. Covers aligned/misaligned buffers, packet roundtrip, encryption roundtrip and delayed service heartbeat using the negotiated key. One pre-existing-style `unused_braces` warning at `src/server/shard/item_move_tests.rs:114` was emitted; no automatic fix applied. Full log: `FFOneUnity/Logs/Studio/server-net-baseline.log`. This is a focused server network unit baseline, not a full server build matrix or Unity/server round trip.

Existing Unity EditMode `FFOne.Tests.NetworkProtocolTests` contains independent accepted vectors, malformed-frame cases, login-cookie bounds, roster fields, world entry UID checks and movement layouts. Other owners include `NetworkSessionTests`, `NetworkShardSessionTests`, `NetworkWorldContractTests`. Check current results before relying on these tests.

Useful existing encrypted character-select vectors for packet `0x12000005`, payload `08 07 06 05 04 03 02 01`, initial key:

- Sequence 0: `0C000000737EE6605C792754663D2667`.
- Sequence 7: `0C000000730EE6605C792754663D2667`.

Reuse these actual codec fixtures; do not substitute tests that only match source strings. Baseline pure unit success does not prove NPC interaction, quest completion, persistence, visual correctness or client/server interoperability. For avatar-related changes verify the actual client's first visible frame, occupied roster portraits, creation and world entry.

## World map clock

The shard starts at noon. The default rate is 0.2 game minutes per second.
One game minute always occupies 5,000 clock units. After successful world entry
and the Nano book, the shard sends one `0x31000152` frame before loading
completion. Its only field is a little-endian i32 containing clock units
since in-game midnight in the range 0 through 7,199,999. The 2700-byte
entry and its existing server timestamp are unchanged.

An administrator can set `/timescale minutes_per_second`. The shard samples
the current phase before changing rate and broadcasts `0x31000159` with
that i32 phase followed by a little-endian f32 rate. Zero pauses the clock.
Reject negative and non-finite rates. Once set, the shard also sends this
frame after `0x31000152` on entry. The rate applies to the map clock and
to the day/night cycle when that option is enabled.

The client uses a monotonic timer from receipt, including time spent loading.
It discards the sample on world exit and hides the map clock without a sample.
The clock has no effect on simulation, gameplay timers or the NanoCom clock.

## Player appearance in the world

On change, at most ten times per second, the client sends `0x130000b3`
with four bytes in order. These are Nano size in percent (50–100), flags
(bit 0 for a hidden weapon, bit 1 for head tracking), signed pitch in
degrees (−30 to 30) and signed yaw in degrees (−84 to 84). Reserved bits
and both angles when tracking is off must be zero.

The shard uses the sender's identity, validates the fields and forwards
`0x3100015a` with a little-endian i32 player ID preceding those four bytes.
It retains the pose during the session and sends a non-default pose after
the player enters another client's view. These fields are cosmetic.

## Radar

The shard owns one target per player with the MiniMapEnemy buff (13). It
sends only that player `0x31000153` when the target or its position changes.
The 16-byte payload is four signed little-endian i32 values in order of NPC
instance ID, X, Y, Z in server units. Four zeroes remove the marker. Unity
uses the local actor when available and the transmitted position outside
replica range. A target does not replace a tracked mission.

At least 11 living, visible, attackable mobs must be within 10,000 units
in the same instance. Each eligible spawn has equal selection probability.
Mobs with no base currency still count toward the threshold but cannot be
selected. A death starts a seven-second delay even when another player
gets the kill. The next selection excludes the last spawn. A player with
ordinary solo or party kill credit receives the bonus only for their own
marked spawn.

One of three equally likely bonuses applies before normal reward rates.
Taros become 10 times the base amount, FM becomes 5 times the base amount,
or one chest is guaranteed. There is no independent ordinary chest roll
on the two currency branches. For a guaranteed chest the five standard weights
change from 10/50/25/10/5 to 10/42/25/15/8. A single fixed chest stays
fixed. With no free inventory slot, the two currencies split the roll
equally. Quest rewards are independent.

## Vendor catalogue and buyback

FFOne extends the 0104 vendor listing reply `0x3100005c` to 50 rows of 24 bytes
(1200 bytes total). Unused rows are zero-filled. Keep source slot indices when
filtering the catalogue. The client and shard must be updated together because
this replaces the original fixed 20-row reply.

The client and shard keep the 15 most recent unredeemed sales per player for
the session. Each successful sale appends one entry and evicts the oldest entry
if full. A failed sale or restore leaves the list intact. The shard validates
the item, destination slot and balance before removing a matching sale.

## Nano Summoner

The Power Shopkeeper (Dexbot 1982) sells general item 183, type 7, for 1,000
taros each. A stack holds up to ten. The client stores three presets per server
and character. Choosing one sends its contents to the shard in a single request.
Opening or cancelling the picker sends nothing.

| Packet | Payload in wire order |
| --- | --- |
| `0x130000b1` | 16 bytes. Inventory slot (0–49) and three Nano IDs, all little-endian i32. Zero denotes an empty Nano slot. |
| `0x31000154` | 32 bytes. Inventory slot (i32), remaining stack (12-byte `sItemBase`, all zeroes after the last use), three equipped Nano IDs (i32 each), active Nano slot (i32, −1 if none). |
| `0x31000155` | 4 bytes. Error code 1 (i32). |

The shard checks the exact request length, the living player's inventory and
trade state, and ownership and tuning of each distinct nonzero Nano. A failed
request, including a repeat of the current selection, leaves the stack and all
Nano slots unchanged. A successful request spends one item and replaces all
three slots atomically, without granting station access. If the active slot
changes its occupant, the shard removes the old passive effect and recalls the
companion. The regular `0x3100002a` broadcast follows the owner's success reply.

## Race cancellation and instance exits

Manual cancellation from NanoCom or the start agent sends `0x1300005d` with the
placed start NPC ID. On success the shard sends `0x310000a8` and a GOTO to a
respawn point in the same instance. A denied cancellation leaves an unexpired
race active.

The exit confirmation authorizes one warp request. A committed portal clears
each passenger's race on the shard. The client clears the timer, rings and any
pending race request on `WarpOk` (`0x31000090`), including for a passenger
without a local request. Declining the prompt or receiving `WarpFail` preserves
the run.

Buddy travel (`0x13000051`, 12 bytes) sends the friend's i64 UID, an i8
slot index and three padding bytes. It requires a mutual, unblocked friendship on the same shard and
the same Past/Future flag. Both players must be in the public overworld or
share the exact map, instance number and channel. Public overworld channels
can change if space is available. The shard rejects travel while racing or
on the Skyway. It sends buddy success (`0x31000101`, one byte) before GOTO
(`0x31000031`, three i32 coordinates), updates interest immediately and starts
the 60-second cooldown. Failures (`0x310000c9`, i64 UID and i32 error code)
leave position, race and cooldown untouched.

## Stored buddy messages

The client uses the standard free or menu chat request (`0x13000037` or
`0x13000038`) regardless of presence.
For a recipient outside the local loaded roster the shard stores the text in
`BuddyMessages` before sending the normal echo. The inbox holds 50 messages,
matching the buddy tab history. A rejected request returns `0x3100006a` or
`0x3100006c` with error code, recipient UID, text and emote. Online remote
shards receive an inbox notification through the login server. Both hops
(`0x32000018` to login and `0x23000015` to shard) carry the recipient's i64 UID.

After the buddy list, `0x31000170` carries a positive message ID, sender UID,
recipient UID (three little-endian i64 values), and 128 UTF-16LE units, 280
bytes in total. The client deduplicates messages for the session. It sends
`0x130000c0` with the 8-byte message ID when the buddy tab shows that line,
including any active friend filter. The shard deletes only the authenticated
recipient's acknowledged row. It discards messages from removed or blocked
friends before delivery. A disconnect before acknowledgement leaves the
message for the next login.

## Personal Future skip

The left side of the Enter menu in the Future overworld offers the time
machine shortcut. It uses the 32-byte time-lab request
`0x13000088`. Its eight little-endian i32 words are
`[0, 0x40000000, 4, 0, 4, 0, 0, 0]`. The regular time-lab button keeps
the second word at zero and the usual level and group rules.

The shard checks the authenticated account for another saved character with
`PayZoneFlag` set. The requesting character must have finished the tutorial
and still be in the Future. Only that character takes route 28. The shard
authorizes guide selection below level 4 at console 1175 in that specific
lab instance. Leaving via the return portal or logging out discards this
authorization and preserves the character's level, missions and Nanos.
Guide changes outside the lab require the Guide Changer (3035) and level 4.
The guide request carries only the guide ID, so the shard checks proximity
to the machine. The client can retry departure with a previously chosen guide.

The shard commits the Past flag and position on route 76. For a shortcut
traveler the same transaction raises the level to at least 4, completes growth
missions 504, 512 and 516 and grants missing Nanos 2, 3 and 4. It preserves
existing tuning and FM. Any next Nano mission earned with banked FM is
included in the same transaction. Rejected warps leave progression unchanged.
The client updates its roster's Past flag on the corresponding `WarpOk`.
After acknowledging `LOADING_COMPLETE`, the shard sends any task removals,
level change, mission completions (`0x310000de`, one i32 mission ID) and Nano
creation updates once, followed by the next mission start if applicable.
The client uses its own level confirmation for the
roster level. A reconnect loads committed progress from the saved player.

## Nano Converter

The Power Shopkeeper (1982) sells general item 184 for 200,000 Taros with a
stack limit of three. The client pins the Summoner and Converter above other
offers while keeping the original purchase slot for each row.

The 12-byte request `0x130000b2` carries inventory slot, summoned Nano ID and
destination style as three little-endian i32 words. The shard checks the
live summon, rejects its current style and validates the inventory stack
before spending one item. The 24-byte success `0x31000156` returns slot,
remaining 12-byte item, Nano ID and new style. The 4-byte failure
`0x31000157` carries an error code. A conversion leaves stamina, tuning,
cooldowns and equipment intact.

The owner's world-entry Nano bank, Nano book pages, peer appearance and
Nano activation broadcasts encode the style in the high byte of the
stamina word. Zero uses XDT, 1 means Adaptium, 2 means
Blastons and 3 means Cosmix. The low byte retains stamina (0–150).
Combat, regen and party frames keep ordinary stamina. The persisted
`Nanos.StyleOverride` defaults to -1 for existing characters, or stores
the selected combat style 0–2 for that character and Nano.

## Extended mission journal

The existing XDT field `m_iHMissionType` selects the category. A mission uses the
same category throughout its task chain. The authoring dropdown updates all stages.

| ID | Category | Active limit | Mission waypoint | Contact icon |
| --- | --- | --- | --- | --- |
| 1 | Guide | 1 | yes | yes |
| 2 | Nano | 1 | yes | yes |
| 3 | World | 4 | yes | yes |
| 4 | World event | 12 | no | yes |
| 5 | Temporary | 4 | yes | yes |
| 6 | Secret | 4 | no | no |
| 7 | Technical | no category cap | no | no |

The journal groups Nano first, then Guide, World and types 4–7 in order.
Only administrators see technical entries. Technical tasks use the same
validated requests, skip mission confirmations, sound and calls, and cannot
be selected as the tracked mission. An NPC interaction can silently start or
finish them alongside its ordinary services. The existing 2048 mission flags
and separate 50-slot quest inventory still apply.

The 2700-byte world entry keeps its nine 52-byte `sRunningQuest` rows.
Slots 0–5 retain their former meanings and slots 6–8 carry the first three
new entries. More entries follow immediately in `0x31000148` pages before
pending completion branch replies. Each page contains two little-endian i32
words (absolute slot offset starting at 9, count 1–64), then that many
`sRunningQuest` rows with task ID and three kill IDs, kill counts, quest
item IDs and required counts. Page restoration emits no live task starts.
SQLite and PostgreSQL save the full journal and write kill counts in XDT
enemy order. A successful new start for a completed mission clears its
client completion flag to reflect an administrative restart.

On abandonment, `0x31000039` with location 2 clears one quest inventory
counter. It leaves pending location 1 item deletion requests untouched.

## Monkey Skyway and Slider

The 0104 transportation request `0x13000069` has four signed little-endian words.
The client sends the placed NPC ID, trip ID, item location 4 and slot 0.
FFOne reserves bit 30 of the trip ID (`0x40000000`) for Turbo Time.
Ordinary trips retain their existing bytes. Only Monkey Skyway accepts this bit.
The shard removes the bit before table lookup, checks both registrations, source
NPC, proximity, available funds and route availability, and rejects a second
departure during a flight. A successful reply quotes the balance after the
fare. The shard deducts the quoted fare once at landing, as for ordinary trips.

Turbo doubles the fare and sends the same waypoints every 500 ms instead of
1000 ms. In the 20-byte flight frame `0x310000da`, the word at offset 16 is
the speed in server units per second. Zero retains one-second interpolation.
For Turbo the shard sends twice the segment distance and both local and remote
riders interpolate at this speed.

The shared XDT maps trips 107–114 to routes 69–76. Their flight paths in
`RustyFusion/tabledata/paths.json` use FFOne waypoints between existing
boarding and landing positions. Each return trip reverses the same path.
Slider runs at 2000 server units per second and slows to 450 near stops.
Its cyclic path lists each of the 18 stops once, including the closing seam.

## NPC interaction and artwork

Keep the existing NPC number. For a location without a model, set
`m_iHNpc` below zero. Category `m_iNpcType = 112` allows interaction
without a mission, shop or transport link. Other invisible locations
require an available interaction. The shard's visibility and interaction
flags still apply.

NPC rows accept these optional FFOne fields.

| Field | Value |
| --- | --- |
| `_ffoneMapIcon` | Address of a Texture2D used on the world map, minimap and compass. Keep `m_iMapIcon` for the map filter and fallback. |
| `_ffoneOverheadIcon` | Address of a transparent Texture2D applied to a single instance of the ES681 billboard. |
| `_ffoneOverheadEffect` | Numeric ES prefab ID used when no custom overhead texture is assigned. |

For a quick check, `ui/en/world-map/markers/map_icon_27` is an existing
texture address. Publish new textures with the client. A visible mission
indicator takes priority over an NPC's service artwork.

## Appearance colors

Existing color numbers are unchanged, including the 72 swatches at
55–126. Faces 13 and 14 use numbered eye artwork (1–10) exclusively.
Other faces support a literal RGB iris color. All hairstyles support RGB.
SQLite, PostgreSQL and the in-memory style store literal colors as
`0x01RRGGBB` in the existing integer fields, including `0x01000000` for black.

The 76-byte 0104 style retains its size and offsets. Bits 4 and 5 of
`iBody` (offset 69) respectively mark RGB hair and eyes. Mask off both
bits to read the build (0–2). The corresponding color byte (65 or 67)
holds red as an unsigned byte. The unused `iClass` word holds two
little-endian `0xGGBB` halves, hair at 72 and eyes at 74. Unmarked
colors retain their signed palette index. Creation, roster, world load,
barber, observer and buddy styles use this same layout. Update client and
server together before using literal colors.

## Live world edits

The client sends UTF-8 JSON in `0x130000b0`. The shard validates access,
identities, bounds and revisions and replies with `0x31000150`. Persistent
placements, mission edits and NPC dialogue live in the shard's `*.world-edits.json`
beside its configured database path. Back up this file with the world.
The shard replays overrides on startup. Clients refresh placements on map
invalidation and receive mission overrides in `0x31000151` on entry and
during play. A waypoint references an NPC type, so moving a placement
also moves its map destination. Clients discard these changes on logout.
The source XDT and Unity assets remain the base data.

The `dialogue` editor action targets a friendly NPC type. Its `dialogue`
object contains `ty` (NPC type), `airborne` (defaults to false), `en` and
`ru` (up to 240 Unicode characters each). The shard broadcasts the object
as `0x31000158` on entry and after a successful edit. Blank localized lines
suppress the head-landing bubble. The client checks the local character
controller's support and flight state before starting a conversation.

### NPC route editor

The same world edit request and reply packets carry route actions. The shard
checks administrator access before looking up routes. The `routes` action lists
the current map's stored routes and, on the overworld, the NPC paths from
`paths.json`. A row contains `key`, `name`, `count`, `cycle`, `fast` and the
first point's `x`, `y`, `z`. Original keys have the form `npc:123`. Newly
recorded routes use `route:<uuid>`.

The `saveRoute` action carries a `route` object with the map number, a name of
up to 40 characters, `cycle`, `fast` and 2–80 `points` in server coordinates.
The full edit fits in one 4092-byte JSON payload. `renameRoute` takes the key
and name. Both return the route key. The shard saves routes and names beside
the other world edits, preserving the original path catalogue.

The GM-only `assignRoute` action takes a nearby permanent individual NPC's
`row.key` and `row.revision` plus `route.key`. The placement moves to the first
point. Fast routes use the run style and 800 cm/s. Slow routes use walking
at 300 cm/s with the usual civilian speed limit. Source paths retain their
original timing. Cycles include the segment from the last point to the first.

The `playRoute` action takes `route.key`. A successful preview sends GOTO
within the current instance before its paged reply with `warped` set. Each
point has `x`, `y`, `z`, `speed` in cm/s and `stop` in seconds. Unity drives
the avatar through the regular movement channel after the destination loads.
