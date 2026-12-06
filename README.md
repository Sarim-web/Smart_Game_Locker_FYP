# GAMORAX — till Semester 7th

All data is stored in a **SQLite database** (`gamorax.db`). Login is username + password. One Parent (set up on first run, with a recovery key); Child accounts are made by the Parent in Settings.

Login + Parent setup + glassy dashboard + unified game library with **Add Game** (Steam, Epic Games, Riot Games, GOG,
or any .exe) + auto-detect of new installs + measured play time + one shared daily countdown with a time check.

## Folder structure

```
Smart_Game_Locker_FYP/
├─ GAMORAX.slnx                   solution (.NET 10)
├─ Directory.Build.props          settings shared by every project (nullable, implicit usings, ...)
├─ global.json  .editorconfig  .gitignore  NOTICE.md
├─ src/
│  ├─ GAMORAX.Contracts/          shared data shapes only, references nothing
│  │  └─ Dtos/TimerState.cs         what the timer overlay shows (+ TimerMood)
│  ├─ GAMORAX.Core/               ALL logic, no UI
│  │  ├─ Domain/Entities/           Game, UserAccount, ActivityEntry / DailyUsage
│  │  ├─ Application/
│  │  │  ├─ Accounts/AuthService.cs        parent setup, child accounts, sign in, recovery key, lockout
│  │  │  ├─ Library/GameLibraryService.cs  add (no duplicates), remove, lock, launch (Games + Activity tables)
│  │  │  ├─ Sessions/PlaytimeTracker.cs    measures how long library games run (DailyUsage table)
│  │  │  ├─ Sessions/PlayTimeBudget.cs     each child's own daily budget, shared by all games (Budget table)
│  │  │  ├─ Sessions/SessionTimer.cs       timer rules (warnings, format) + daily limit, cached (Settings table)
│  │  │  ├─ Enforcement/GameCloser.cs      closes games when time is up (polite, then forced)
│  │  │  ├─ Analytics/DashboardService.cs  numbers for the cards and the weekly chart
│  │  │  └─ Diagnostics/ Identification/ Maturity/ Policy/   (empty, later modules)
│  │  └─ Infrastructure/
│  │     ├─ Storage/Database.cs        SQLite: creates the tables, SQL helpers, one-time import of old JSON data
│  │     ├─ Catalog/                   Steam, Epic, Riot, GOG scanners + manual .exe + InstallWatcher (auto-detect)
│  │     └─ Ai/ WindowsInterop/        (empty, later modules)
│  ├─ GAMORAX.Service/            Windows Service (placeholder: tamper-proof enforcement comes here)
│  ├─ GAMORAX.Overlay/            TimerWindow (the pop-up countdown HUD) + GlobalHotKey (Alt+V); only knows Contracts
│  └─ GAMORAX.UI/                 WPF screens (builds GAMORAX.exe)
│     ├─ AppServices.cs             the ONE place that creates the Core services; windows get them as interfaces
│     ├─ App.xaml.cs                start-up: builds AppServices, opens the login window
│     ├─ Styles/ Controls/ Helpers/
│     └─ Views/                     LoginWindow (Parent setup, Sign In, Forgot password), MainWindow (incl. Settings page), AddGameWindow, LimitWindow, ExtraTimeWindow, ChildAccountWindow
├─ tests/GAMORAX.Core.Tests/      xUnit tests (90), including DatabaseTests and RolesAndPerChildTests
└─ assets/  docs/  ml-pipeline/  scripts/   placeholders for the later modules (models, SRDS, ML training, service install)
```

### Dependency rules

- Contracts → nothing
- Core → Contracts
- Service → Contracts, Core
- Overlay → Contracts (never UI)
- UI → Contracts, Overlay
- Core.Tests → Core, Contracts

**Temporary exception:** UI also references Core, because the Service and its IPC (named pipes) do not exist yet.
When they do, that one reference in `GAMORAX.UI.csproj` is removed and the UI talks to the Service instead.

## Run

```powershell
Set-Location 'C:\Users\Sarim Ahmed\NO_SYNC\Private and Confidential\FYP\SmartGameLocker\Smart_Game_Locker_FYP'
dotnet run --project .\src\GAMORAX.UI\GAMORAX.UI.csproj
dotnet test .\GAMORAX.slnx
```

## Database (SQLite)

- One file: `%LocalAppData%\GAMORAX\dev-data\gamorax.db`. No server, no internet, nothing to install
  (the `Microsoft.Data.Sqlite` package carries the SQLite engine). Open it with any SQLite viewer (e.g. DB Browser for SQLite) to show the tables.
- **Plain SQLite — not encrypted yet.** Encryption (SQLCipher) will be added later in `Database.cs` only.
- Tables are created automatically on first start (`Database.Schema`):

| Table | Key | What it stores |
|---|---|---|
| `Users` | `Username` (not case-sensitive) | display name, role (0 Parent / 1 Child), PBKDF2 hash + salt + rounds, created on, recovery-key hash (Parent), failed sign-ins / lockouts / locked until |
| `Games` | `Id` + **UNIQUE** (`Source`, `LauncherId`) | name, launcher, install folder, .exe, launch target, cover, locked, added / last played |
| `Activity` | `Id` (auto number) | "Added from Steam", "Launched", … (newest 50 kept) |
| `DailyUsage` | (`Username`, `Date`, `GameId`) | seconds each game ran per day **per user** (dashboard + chart). Older databases are upgraded once; their old rows keep an empty user |
| `Budget` | (`Username`, `Date`) | seconds used today + parent's extra seconds (the countdown) |
| `Settings` | `Key` | `DailyMinutes` (daily limit), `ImportedFromJson` |

- Every query uses **parameters** (`$name`), never values glued into the SQL text, so SQL injection is not possible
  (`DatabaseTests.Parameters_StopSqlInjection`).
- **"Upsert"** for counters: `INSERT … ON CONFLICT … DO UPDATE SET Seconds = Seconds + excluded.Seconds`
  — one row per game per day / per user per day.
- **Old data is not lost:** on first start the old JSON files (users, library, activity, usage, budget, daily limit)
  are copied into the database once. The JSON files are left untouched.
- **Damaged database:** if `gamorax.db` is corrupt it is renamed to `gamorax.db.corrupt` and a fresh database is created
  (the app keeps working).

Viva in one line: *"All data is in one SQLite file. `Database.cs` creates the tables and runs parameterized SQL;
the services only call it. Encryption (SQLCipher, from the storage module) can be added there later without changing the rest."*

## Accounts and sign-in

- **First run** opens **Set up the parent account**. There is exactly **one Parent**; its password needs 8+ characters with letters and numbers.
- Right after setup the Parent sees a **recovery key** once (e.g. `K7QM-4XPD-9TRB`, stored only as a hash) and must tick
  "I have written it down" to continue.
- **Sign In has a Child | Parent toggle.** The account must match the chosen side. A wrong side is only mentioned after the
  password was right ("This is the parent account. Choose Parent above"), so it reveals nothing to someone guessing and is
  not counted as a failed try. "Use recovery key" is shown only on the Parent side; the Child side says to ask a parent.
  After signing out, the toggle stays on the side that signed out.
- **No public sign-up.** Later runs open **Sign In** only. **Child accounts are made by the Parent** in
  **Settings → Children** (add, reset a forgotten password, remove; removing also deletes that child's play time and history).
  A child therefore cannot make a second account to get more play time.
- **Forgot password?** On the sign-in screen, "Use recovery key": parent username + recovery key + new password.
  The used key stops working and a **new key** is shown. The Parent can also make a new key in Settings.
- Passwords: PBKDF2-SHA256, **600,000 rounds**, random salt. Older 100,000-round hashes are upgraded at the next sign-in.
- **Lockout per account, saved in the database** (a restart does not reset it): 5 wrong tries → 30 s, then 1 min, then 5 min.
  Wrong recovery keys count too. Unknown usernames behave the same, so they reveal nothing.
- **Parent auto sign-out** after 10 minutes without mouse or keyboard use on the PC. Children stay signed in (their timer limits them).
- Older databases keep their accounts; new columns are added automatically. A parent with no recovery key yet is offered one in Settings.

## Roles and design (Parent / Child)

| | Parent | Child |
|---|---|---|
| Add / lock / remove games, set the daily limit, give extra time | ✅ | ❌ buttons hidden, **and** refused by the backend |
| Daily time limit | none | own budget per child, every day |
| Dashboard usage numbers and chart | everyone's | only their own |
| Games detected while signed in | added unlocked | added **locked** until the Parent unlocks them |
| Settings page (two tabs) | **Manage Children** (Children + Account with recovery key) · **About** | **Account** · **About** |
| Create / reset / remove child accounts | ✅ | ❌ |
| Menu pages (Lock Rules, Reports, Parental Control) | "Coming soon" | "Coming soon" |

- **The backend decides, not the screen** (encapsulation): `GameLibraryService.SetLocked(actingUser, …)`, `RemoveGame`,
  `AddGame(s)`, `PlayTimeBudget.AddMinutes` / `AdjustToday` and `TimeLimitSettings.SetDailyMinutes` call `AccessPolicy.RequireParent`
  and throw for a child. Hiding the buttons is only for tidiness.
- **Interfaces + constructor injection** (abstraction, dependency inversion): the screens only see `IAuthService`,
  `IGameLibrary`, `IPlaytimeTracker`, `IPlayTimeBudget`, `ITimeLimitSettings`, `IGameScanner`, `IGameCloser`.
  `AppServices.CreateLocal` is the one place that picks the real classes, so the Windows Service client can replace
  the local code later without touching any window.
- **Safer tracker**: the 5-second check never overlaps itself, errors go to `errors.log` instead of a pop-up every
  5 seconds, and the daily limit is kept in memory instead of being read from the database every second.

## How the main features work

| Feature | How |
|---|---|
| Find games | Reads each launcher's install records: Steam `.acf`, Epic `.item` JSON, Riot `.yaml`, GOG registry |
| No duplicates | Same launcher + id, same .exe, or same install folder (case/slash-insensitive) — checked in C#, and the database's UNIQUE index refuses the same launcher game twice |
| Shortcut cards | Steam cover → else .exe icon → else coloured initials |
| Launch | `steam://rungameid/ID`, Epic launcher link, Riot Client `--launch-product`, or the .exe; locked games refused |
| Playtime | Every 5 s, running .exe paths inside a game's folder add 5 s to today's usage |
| New-install notice | `InstallWatcher` — Windows notifies us when Steam writes `appmanifest_*.acf` or Epic writes `*.item`. It **only notifies**: a message names the new game and the **Auto-Detect Games** quick action shows "N new games found · click to add" in green. Nothing is added until someone clicks it, so the button stays the one place games are added |
| Which games must close | `GameRules.WhatMustClose` (every 5 s), for games started **from GAMORAX or from anywhere else** (Steam, desktop shortcut…): **nobody signed in** → every game closes; **child** → locked games, launcher games not in the library, and every game once time is used up close; **parent** → nothing closes. Allowed games started outside GAMORAX are timed like any other. `GameGuard` asks the game to close, then ends it 10 s later |
| Unlisted games | A game not in the library is recognised only by its folder: `steamapps\common`, `Epic Games`, `Riot Games`, `GOG Games`, `GOG Galaxy\Games`, `XboxGames`, `EA Games`, `Ubisoft Game Launcher\games` (launchers and redistributable helpers are skipped). The child is told to use Auto-Detect and ask a parent to unlock it |
| Leaving GAMORAX | Dashboard ✕ **signs out** (GAMORAX keeps running); the login screen ✕ **minimises**. Only the parent can quit: Settings → Account → **Exit GAMORAX** (with a confirmation). Windows shutdown / sign-out still closes it |
| One copy only | A named mutex (per data folder) lets only one GAMORAX run: two copies would charge the same child twice. Starting it again brings the open window to the front (also when minimised) and the second copy quits |
| Home time zone | Days are counted in the **home time zone** saved on first start (`HomeClock`), so changing the Windows time zone does not start a new day. The parent sees a warning in Settings → Account if Windows uses a different zone and can switch to it |
| Recovery key | Shown once in a dialog with a selectable key and a **Copy** button (also after Settings → New recovery key) |
| How time is calculated | **Children only.** Every child has their **own** daily budget, shared by all their games (one child using up their time does not affect another child who signs in later): `remaining = daily limit + parent's extra − time used today`. Every 5 s, if a library game ran, the real elapsed time (max 30 s, so sleep mode is not counted) is added once to *used today*. Stored in the `Budget` table, so a restart does not reset it; midnight starts a new day |
| Switching games | Only **one** timer window. Game A → Game B continues the same countdown. No game running → paused |
| HUD pop-up | The timer HUD is **not** on screen all the time: it shows for **10 s** when a game starts and when 5 min / 1 min / 0 are left, then hides itself (it stays while the mouse is over it). **Alt+V** shows it (or hides it) from anywhere, also in a game: a Windows hotkey (`RegisterHotKey`), so the game never receives the key and keeps focus |
| Daily limit | Parent: Dashboard → Quick Actions → **Daily Time Limit** (1–600 min, default 60) — the minutes **each child** gets per day. The Parent has no limit: the HUD shows the Parent's play time instead of a countdown |
| Auto-detect games | Parent **and child**: Quick Actions → **Auto-Detect Games**. A circular loading spinner (`Controls/LoadingSpinner`) covers the dashboard while Steam, Epic Games, Riot Games and GOG are scanned in the background. Afterwards it shows how many new games were added, with a count per launcher, then closes itself after 3 s. A parent's finds are playable at once. A child's finds are added **locked**: they cannot be launched until a parent unlocks them, and only a parent can unlock (`GameLibraryService.AddDetectedGames` / `SetLocked`). Detecting again never re-locks a game that is already in the library. The **Add Games** dialog uses the same spinner while it scans |
| Add a game by hand | Parent: the **Add Game** button on the Games page or the empty library (Browse .exe…). It is no longer a quick action: Auto-Detect covers the usual case |
| Extra time for one child | Parent: Quick Actions → **Extra Time** → pick a child → −15 / −5 / +5 / +15 / +30 min, **today only**, saved at once. Taking time away stops at zero (`PlayTimeBudget.AdjustToday`) |
| Time check | ≤ 5 min: amber warning; ≤ 1 min: "save your game"; 0: "Time's up!", the game is asked to close, and ended 10 s later if still running. Only the game's own processes, never the launcher. Restarted games are closed again; GAMORAX refuses new launches |
| No lag while gaming | Light timer window (no transparency/animation, never takes focus), GAMORAX lowers its own CPU priority while a game runs. Measured: ≈ 0.2 % CPU with a game running (8-core PC) |

## Limitations (honest)

- SQLite is **not encrypted** yet (planned: SQLCipher, last step).
- The checks run **inside GAMORAX**: ✕ no longer stops them, but ending GAMORAX in **Task Manager** does (tamper-proof enforcement = Windows Service, teammate's module). A game running **as administrator** is invisible to GAMORAX and cannot be ended.
- Games that are not in the library are closed only when they sit in a launcher's game folder. A random `.exe` (e.g. in Downloads) cannot be told apart from homework or other programs, so it is left alone.
- The home time zone stops time-zone tricks, but a Windows user with **administrator** rights can still change the clock itself.
- Time is charged to whoever is **signed in**: if a child plays while the Parent is signed in, it counts as the Parent's (unlimited) time.
- The timer is visible over windowed / borderless games, not over **exclusive** fullscreen.
- The new-install notice covers Steam and Epic; the Auto-Detect Games button finds Steam, Epic, Riot and GOG games. Tested with simulated Steam files.
- The matching project copy is in `C:\Users\Sarim Ahmed\NO_SYNC\Private and Confidential\FYP\SmartGameLocker\GAMORAX`. Both project folders use `%LocalAppData%\GAMORAX\dev-data\gamorax.db`; legacy JSON files are imported once and are not updated afterward.
