# OVERWATCH plug-in point

A small public interface for other BepInEx plug-ins. It is passive: with no plug-in using it, OVERWATCH behaves exactly as without it.
Everything lives in `Overwatch.Api` (`OverwatchApi`). Calls are safe from any thread; events are raised on the game's main thread.

Add a reference to `Overwatch.dll` and a soft dependency on the plug-in GUID `Overwatch` in your own plug-in, so yours loads with or without it.

## Speak

```csharp
bool OverwatchApi.Speak(OverwatchStation station, OverwatchNet net, string text,
                        OverwatchPriority priority, string speakerCallsign = null);
```

Queues one line through OVERWATCH's own queue: its caption, priority rules, radio effects and reception model.

| Enum | Values |
|---|---|
| `OverwatchStation` | `Awacs`, `Tower`, `Command`, `Ground` |
| `OverwatchNet` | `Command`, `Tactical`, `Air`, `Tower`, `Hq` |
| `OverwatchPriority` | `Routine` < `Normal` < `High` < `Urgent` |

- The line is heard only by listeners tuned to that net (including monitoring), like any other line on it.
- `Urgent` goes ahead of everything else queued on its net and clears lower-priority lines waiting there. `Routine` is
  treated like chatter and is subject to the "reduced radio congestion" setting.
- OVERWATCH says exactly what it is given; it does not filter by importance.
- Returns `false` if the text is empty or OVERWATCH is not in a mission. `true` means accepted for queuing; duplicates
  within a minute and congestion rules can still drop it, as for any radio line.
- `speakerCallsign` picks the synthetic voice (below); `null` uses the station name. Put the callsign in `text` if it should be heard.

### HQ net

`OverwatchNet.Hq` is a fifth radio net for command-centre traffic from other plug-ins. It sits in the channel cycle (next and
previous), on the radio HUD, compact view and net panel, and has its own monitor toggle (the existing "monitor selected
channel" key while HQ is tuned).

- Heard when HQ is the selected channel, or while it is monitored. Config `[RadioChannels] MonitorHq` (default `true`).
- An `Urgent` HQ line is also heard while HQ is neither selected nor monitored, unless `[RadioChannels] HqUrgentAlwaysHeard`
  is set to `false` (default `true`). No other net's rules change.

### Knowing what happened to a line

```csharp
bool OverwatchApi.Speak(OverwatchStation station, OverwatchNet net, string text, OverwatchPriority priority,
                        string speakerCallsign, Action<bool> onDone);
```

Same as `Speak`, plus `onDone`:

- `onDone(true)`: the line was played to the end.
- `onDone(false)`: the line was dropped (replaced in the queue, congestion, duplicate), was not audible on the player's tuning,
  was shown as a caption only, was cut off, or speech synthesis failed. A line that has neither started nor ended within 30
  seconds counts as dropped.
- Called exactly once, on the game's main thread. Not called at all when `Speak` itself returns `false`.
- The overload without `onDone` is unchanged.

### The player's callsign

`string OverwatchApi.PlayerCallsign` is the local player's radio callsign as OVERWATCH uses it in its replies (for example
`Falcon 1-1`), or `null` before a mission is running.

### Player availability

```csharp
event Action<string, bool, string> OverwatchApi.PlayerAvailabilityChanged; // callsign, available, reason
```

Raised on the main thread when OVERWATCH understands that the player can no longer take tasks, or can again.

| Becomes | Reason | When |
|---|---|---|
| unavailable | `winchester`, `bingo`, `rtb` | the player reports Winchester, bingo fuel, or returning to base |
| unavailable | `landed` | the player has been on the ground for 3 seconds |
| available | `checkin`, `available`, `takeoff` | the player checks in or asks for a role, says "available for tasking", or reports airborne or has been airborne for 3 seconds |

Once per change: the player counts as available at the start of a mission, so a check-in while already available raises
nothing, and a second "returning to base" while already unavailable raises nothing.

### Radio log

Each line OVERWATCH plays logs `Radio playback started [...] ... why=<selected|monitored|urgent|direct|player|system>`.
A line dropped because its net is neither tuned nor monitored logs one
`Radio not heard (<net> not tuned or monitored): <first 60 characters>`.

## Voice for lines without a recording

Lines sent through `Speak` have no recording. OVERWATCH speaks them with PocketTTS, a small voice program that runs outside the
game (`pockettts\pockettts-helper.exe` beside Overwatch.dll), builds the audio off the main thread, and plays it through the same
radio filter, reception and queue as recorded lines. The voice for a speaker is
`voices[Fnv1a32(CALLSIGN.ToUpperInvariant()) % voices.Count]` over the helper's ready-made voices (sorted by name; narrowed by
`Synthesis.Voices` when it matches any), so one callsign always sounds the same. Speech failures cannot affect the game: the helper
is a separate process. Until the helper is ready, if it is missing or down, and after three failed lines in a row, lines are
caption-only (one log line says why). Synthetic lines are played on the host or in single-player only; they are not sent to
clients, and on a multiplayer client they are caption-only. The game thread never waits for the helper.

Changelog: the Windows (SAPI) voice was removed; it crashed the game under Mono.

Configuration (`[Voice]`): `Synthesis.Enabled` (default true), `Synthesis.Voices` (comma list of voice-name fragments; empty =
all), `Synthesis.Rate` (-10..10, sent as speed `1 + Rate/20`), `Synthesis.HelperPath` (helper folder; empty = the `pockettts`
folder beside Overwatch.dll).

## Hear the player

```csharp
public delegate bool TranscriptHandler(OverwatchTranscript t);
event TranscriptHandler OverwatchApi.TranscriptHeard;
event TranscriptHandler OverwatchApi.TranscriptUnmatched;
```

`OverwatchTranscript`: `Text`, `Net`, `Station` (station the call is for; `Command` when none was named), `AddressedTo`
(the station or callsign parsed from the opening words, or `""`), `Time` (mission seconds).

- `TranscriptHeard` fires for each player transmission **before** OVERWATCH interprets it. Subscribers run in subscription
  order; the first to return `true` wins. OVERWATCH then does nothing at all with that transmission.
- `TranscriptUnmatched` fires when OVERWATCH is about to answer "unable" or "say again", **before** that line is queued.
  Returning `true` claims it and nothing is said. A line already spoken cannot be taken back.
- A handler that throws is logged and skipped.

### Which nets and reply paths the hooks cover

- `TranscriptHeard` fires for transmissions on the Command, Tactical and Tower nets. Transmissions with no selected net or on the Air net never reach plug-ins or OVERWATCH's interpreter.
- `TranscriptUnmatched` fires only on the Command and Tower nets. A Tactical transmission never reaches it (OVERWATCH gives no reply to Tactical).
- It covers two reply paths: the "unable" / "say again" given for a transmission OVERWATCH could not match to anything, and the "say again" for a transmission whose request it could not make out.
- It does **not** cover the Tower procedure's own "say again" (clearances and arrival procedure), the "say again" given to an AWACS check-in, or "unable" answers to requests OVERWATCH understood but cannot do (for example weather).

## Picture, interpret and radio settings

Four calls for a plug-in that wants to read the situation, hand a transcript back, or set the radio. All are **main thread
only**.

### GetPicture

```csharp
OverwatchPicture OverwatchApi.GetPicture(int maxContacts);
```

What the player's side has **detected**, plus the player's own state. It reads the same snapshot OVERWATCH builds its own
picture and bogey-dope answers from, so a unit the side has not detected never appears (stale tracks and missiles are left
out, as in OVERWATCH's own picture). Returns `null` before a mission or while the player has no aircraft. It never throws:
on an error it logs once and returns `null`.

`OverwatchPicture`: `Callsign`, `AircraftType`, `Weapons` (short summary, for example `2x AAM-36, 4x AGM-48, gun 400`),
`X`, `Y`, `Z` (world position), `AltitudeMeters`, `SpeedKnots`, `HeadingDegrees`, `FuelPercent` (0 to 100), `Airborne`,
`Contacts`.

`OverwatchContact`: `TrackId`, `Kind` (`air`, `ground`, `sea`, `sam` or `structure`), `TypeName`, `Side` (`hostile`,
`unknown` or `friendly`; detected tracks are enemy units, so they read `hostile`), `X`, `Y`, `Z`, `SecondsSinceSeen`.

`Contacts` is nearest the player first (horizontal distance) and holds at most `maxContacts` (zero or less gives an empty
list).

### Interpret

```csharp
bool OverwatchApi.Interpret(OverwatchTranscript transcript);
```

Runs OVERWATCH's normal handling of a transcript (station parsing, intent, dispatch and replies) as if no plug-in had
claimed it. `TranscriptHeard` is **not** raised for it; `TranscriptUnmatched` still is. A station named in the text
("Tower, ...") is parsed as usual. When the text names none, `Station` and `Net` decide the net it is handled on: a Tower
station or net handles on Tower, a Ground station or Tactical net on Tactical, anything else (including HQ and Air, which
carry no commands) on Command. The work runs on the next game tick. Returns `false` when it could not be queued
(OVERWATCH not available, empty text, queue full).

### SetMonitor and SelectNet

```csharp
void OverwatchApi.SetMonitor(OverwatchNet net, bool on);
void OverwatchApi.SelectNet(OverwatchNet net);
```

The same as the player's own buttons. `SetMonitor` switches monitoring of a net on or off and saves it to the
`[RadioChannels]` config; `SelectNet` selects the net like the channel keys do and is ignored while the player is
transmitting. Both write the usual "Radio channel: ..." log line. An unknown net value changes nothing.

## Area missions on the TASK board

```csharp
int  OverwatchApi.AddAreaMission(OverwatchMissionRole role, GPos centre, float radiusMeters, uint preferredTargetId,
                                 string issuerCallsign, string reason, float timeoutSeconds = 1200f);
bool OverwatchApi.RemoveMission(int missionId);
event Action<int, uint, string> OverwatchApi.MissionTargetAssigned;   // mission, target track id, spoken brief
event Action<int>               OverwatchApi.MissionCompleted;
event Action<int, string>       OverwatchApi.MissionCancelled;        // "removed", "timeout", "mission changed", "board full"
```

The mission appears on the map TASK board. AWACS then assigns individual **detected** enemy tracks inside the circle, one at a
time, using OVERWATCH's normal target selection for the role, and briefs bearing and range as it does for a requested task.

| Role | Eligible tracks |
|---|---|
| `Cas` | ground vehicles |
| `Strike` | ground vehicles, buildings, ships |
| `Sead` | radar / air-defence emitters |
| `Cap` | aircraft |
| `MaritimeStrike` | ships |

- `preferredTargetId` (0 = none) is assigned first, but only once it is both detected and inside the area; until then it is ignored.
- With no detected match the mission stays open and is re-checked every 10 s. It re-assigns as targets die. When its targets
  have been found and all destroyed (two empty checks in a row, 10 s apart) AWACS says "task complete" and `MissionCompleted`
  fires once. It also ends on `RemoveMission`, on its timeout (default 20 min), or when the mission changes.
- `GPos` is OVERWATCH's world position (`x` east, `y` up, `z` north, metres, same origin as the game's global position).
- At most 8 missions are open at once.

### Handing tasking to another plug-in

```csharp
OverwatchApi.SetExternalAuthority(true);   // OVERWATCH makes no missions of its own
```

While on, OVERWATCH hides two things: its own strike-opportunity offers (AWACS offering a target), and the suggested-target rows on the TASK board. The caller owns tasking. Missions the player asks for by voice still work.
The config entry `[Tasking] ExternalAuthority` (default off) is only the start-up value; a call to `SetExternalAuthority` overrides it.
Missions a player asks for by voice still work.

## Availability

`OverwatchApi.IsAvailable` is true while OVERWATCH is running in a mission. Requests made while it is false are refused.
