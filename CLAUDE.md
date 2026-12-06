# Supervertaler for Trados – Claude Context

## What this project is
Supervertaler for Trados is a Trados Studio 2024 (v18) plugin that brings key Supervertaler features into the Trados ecosystem. It uses a **tabbed ViewPart** with separate tabs for each feature:

- **TermLens** – live inline terminology display (termbase panel) – fully implemented
- **AI Assistant** – project-aware chat interface in a separate dockable panel – fully implemented (multimodal, TM matches, AI context control)
- **Batch Translate** – AI-powered segment translation – fully implemented (OpenAI/Anthropic/Google)
- **Prompt Library** – custom prompt management – fully implemented (1 default translate prompt, 1 proofreading prompt, 6 QuickLauncher prompts)

### Tech stack
- **Language**: C# / .NET Framework 4.8, SDK-style .csproj
- **Namespace**: `Supervertaler.Trados` (sub-namespaces: `.Controls`, `.Core`, `.Models`, `.Settings`)
- **Build**: `bash build.sh` from repo root (dotnet build → package_plugin.py → deploy)
- **Deploy target**: `%LocalAppData%\Trados\Trados Studio\18\Plugins\Packages\Supervertaler for Trados.sdlplugin` (matches the recommended "This computer for me only" Trados Plugin Installer option; switched from Roaming in v4.19.25)
- **Strong-name key**: `src/Supervertaler.Trados/Supervertaler.Trados.snk` – PublicKeyToken: `6afde1272ae2306a`
  (Trados's `DefaultPluginTypeLoader` refuses unsigned assemblies – this is non-negotiable)

---

## UI architecture

The ViewPart ("Supervertaler for Trados") uses a three-layer structure:

```
TermLensEditorViewPart (AbstractViewPartController)
  └── MainPanelControl (UserControl, IUIControl) – tabbed container
        ├── Tab "TermLens" → TermLensControl (terminology panel with header, flow panel)
        ├── Tab "AI Assistant" → launcher panel (activates the dockable AI Assistant panel)
        └── Tab "Batch Translate" → BatchTranslateControl (scope/prompt/provider, translate button, log)

AiAssistantViewPart (AbstractViewPartController) – planned, separate dockable panel
  └── AiAssistantControl – chat UI (message history, input, context)
```

- `TermLensEditorViewPart` owns the lifecycle, settings, and event routing
- `MainPanelControl` is a thin wrapper holding the `TabControl`
- `TermLensControl` is the existing terminology panel (header with A+/A−/gear buttons, FlowLayoutPanel with TermBlock/WordLabel controls)
- Both `_control` (TermLensControl) and `_mainPanel` (MainPanelControl) are lazy singletons; all existing `_control.Value` references work unchanged

---

## SQLite library: Microsoft.Data.Sqlite (not System.Data.SQLite)

We use **`Microsoft.Data.Sqlite`** + SQLitePCLRaw (native DLL: `e_sqlite3.dll`).

**Do NOT switch to `System.Data.SQLite`** – it uses `SQLite.Interop.dll` with a version-fingerprint
hash scheme (`SI04b638e115f7beb4` etc.) that causes `EntryPointNotFoundException` inside Trados
Studio's plugin environment. The root cause: other apps (memoQ, Glossary Converter) ship their
own `SQLite.Interop.dll` with different hashes, and Windows's DLL loader picks the wrong one.
Microsoft.Data.Sqlite uses standard SQLite3 C entry points – no version-hash conflicts.

`AppInitializer.cs` pre-loads `e_sqlite3.dll` by full path and handles `AssemblyResolve` for all
managed DLLs we ship (Microsoft.Data.Sqlite, SQLitePCLRaw, System.Memory, etc.) because Trados
ships older versions of several .NET Standard polyfills.

---

## MultiTerm .sdltb termbase support

TermLens reads MultiTerm `.sdltb` termbases (JET4/MDB format) attached to the active Trados project
and displays their terms as green chips alongside Supervertaler terms.

- **Primary access**: Opens `.sdltb` files directly via `System.Data.OleDb` – tries JET 4.0 first
  (built into Windows for 32-bit processes, i.e. Trados Studio), then ACE OLEDB 16.0–12.0.
  `MultiTermReader.cs` handles this.
- **Fallback**: If no OleDb driver works, `TerminologyProviderFallback.cs` uses Trados's
  `ITerminologyProviderManager` API for per-segment search with LRU caching.
- **Detection**: `MultiTermProjectDetector.DetectTermbases()` reads the project's
  `TermbaseConfiguration` to find `.sdltb` file paths and language index mappings.
- **Auto-refresh**: File modification timestamps are tracked per `.sdltb` file; on each segment
  change, `HasMultiTermFileChanged()` checks if any file was modified and reloads if so.
- **Read-only**: MultiTerm entries have `IsMultiTerm = true` and negative IDs. Edit/delete/NT
  context menu items are suppressed. Green chip color (`#D4EDDA`).
- **Settings**: MultiTerm termbases appear in the settings grid with "[MultiTerm]" label and
  green tint. Read toggles visibility; Write and Project are always disabled.
- **IDs**: Synthetic negative IDs derived from the file path hash, avoiding collision with
  SQLite rowids from Supervertaler termbases.

---

## Key files

| File | Purpose |
|------|---------|
| `src/Supervertaler.Trados/TermLensEditorViewPart.cs` | Main ViewPart controller – Initialize(), segment events, settings, Alt+digit chords |
| `src/Supervertaler.Trados/Controls/MainPanelControl.cs` | Tabbed container (IUIControl) – hosts TermLens tab and future AI tabs |
| `src/Supervertaler.Trados/Controls/TermLensControl.cs` | TermLens terminology panel – header bar, FlowLayoutPanel with term blocks |
| `src/Supervertaler.Trados/Controls/TermBlock.cs` | Individual term chip (custom-painted) + WordLabel for unmatched words |
| `src/Supervertaler.Trados/AppInitializer.cs` | Runs at Trados startup; pre-loads `e_sqlite3.dll`, registers `AssemblyResolve` |
| `src/Supervertaler.Trados/Core/TermbaseReader.cs` | SQLite reader – Open(), LoadAllTerms(), InsertTerm(), InsertTermBatch(), UpdateTerm() |
| `src/Supervertaler.Trados/Core/TermMatcher.cs` | In-memory term matching + incremental AddEntry()/RemoveEntry() + MergeIndex() for MultiTerm |
| `src/Supervertaler.Trados/Core/MultiTermReader.cs` | Opens .sdltb files via OleDb (JET 4.0 / ACE), bulk-loads terms |
| `src/Supervertaler.Trados/Core/MultiTermProjectDetector.cs` | Detects MultiTerm termbases from active Trados project |
| `src/Supervertaler.Trados/Core/TerminologyProviderFallback.cs` | API fallback for per-segment search when OleDb fails |
| `src/Supervertaler.Trados/Settings/TermLensSettings.cs` | JSON settings at `%LocalAppData%\Supervertaler.Trados\settings.json` |
| `src/Supervertaler.Trados/Settings/TermLensSettingsForm.cs` | Settings dialog – termbase picker, termbase management, import/export |
| `src/Supervertaler.Trados/Supervertaler.Trados.plugin.xml` | Extension manifest (UTF-16 LE – edit via Python to preserve encoding) |
| `src/Supervertaler.Trados/Core/HelpSystem.cs` | Context-sensitive help – maps UI elements to GitBook docs pages |
| `build.sh` | Build → package → deploy script; aborts if Trados is running |
| `package_plugin.py` | Creates OPC-format `.sdlplugin` (NOT plain ZIP – needs `[Content_Types].xml`, `_rels/`) |
| `tools/StudioReferenceCheck/` | build.sh runs it on every package before installing: Studio refuses a plugin whose DLL references an `Sdl.*` assembly missing from its `pluginconfig.xml` (e.g. `Sdl.Desktop.Platform`) – reach such parts by reflection |
| `src/Supervertaler.Trados/Core/StudioEditor.cs` | Use `StudioEditor.Controller` instead of `GetController<EditorController>()` (build.sh enforces it): the latter sets the Editor view up early and Studio then fails to open a first document that reports parsing messages |
| `src/Supervertaler.Trados/SuperVault/` | EverTM (called SuperVault until Nov 2026; code, folder and class names still say SuperVault/Vault) as a Studio TM provider (lookup + concordance; no Update yet), with its own memory (`evertm\evertm.db` in the data folder; an old `supervault\supervault.db` is renamed on first start, see `VaultLibrary.MoveToNewName`; old projects keep the `supervault:///` URI, which the factory still takes) filled by importing TMX, `.sdltm` (`SuperVaultImport`, public TM API) or optionally a Workbench DB - it must never need Workbench. Store, index, tag mapping and scoring are shared code in `core/src/SuperVault` and `core/supervault` (Lucene.NET, opt-in). Its results set `TextReplacements`/`PlaceableFormatChanges` high on purpose: that is what keeps Studio's cross-TM "multiple translations" penalty off the client TM's 100% matches - do not "tidy" it away |
| `tools/SuperVaultCheck/` | Offline proof of the above in Studio's own `Cascade` with a real file TM, for Studio 2024 (x86) and 2026 (x64); `kit <folder>` writes the acceptance-test document and TMX |

### External resources

| What | URL / Path |
|------|------------|
| Website (Trados page) | `https://supervertaler.com/trados.html` (source: `Supervertaler-Workbench` repo `docs/trados.html`) |
| Documentation | `https://docs.supervertaler.com/trados/` (Astro/Starlight site on Cloudflare Pages, source in [`Supervertaler-Help`](https://github.com/Supervertaler/Supervertaler-Help) repo) |
| Docs source (git-synced) | `docs/` in this repo |

---

## Build / deploy rules

- **Changing a keyboard shortcut means editing `Supervertaler.Trados.plugin.xml` too — the `[Shortcut]` attribute alone does nothing.** Studio registers shortcuts from the *manifest*, which is checked in and hand-maintained (`bump_version.py` only rewrites versions in it; nothing regenerates it from the assembly). Change the attribute alone and the build succeeds, the plugin loads, and the old key is still bound — with the right-click menu still showing it. Caught the hard way when QuickLauncher moved to Alt+Q in 20.184.
  - The value is a `System.Windows.Forms.Keys` flags enum as a plain integer: `Q`=`0x51`=81, `Control`=`0x20000`=131072, `Alt`=`0x40000`=262144, `Shift`=`0x10000`=65536. So Ctrl+Q is 131153 and Alt+Q is 262225. Find the `<extension>` block for the action class, then its `ShortcutAttribute` → `constructorArgs` → `arg`.
  - **UTF-16 LE with a BOM**: edit via Python with `newline=''` on **both** the read and the write. Universal-newline mode on read turns CRLF into LF and the write then loses one byte per line — an 1756-byte diff on a file where the intended change is zero bytes. Check the byte-size delta afterwards; it should be 0 for a same-digit-count swap.
  - Also update: the About dialog's shortcut list, the help docs (a shortcut is typically referenced on 5-10 pages), and the conflict table if the old or new key collides with a Trados default.
- **Pane icons and the plugin name live in a resource bundle built by a script, not in `PluginResources.resx`.** The `[ViewPart(Icon = "...")]` attribute and the matching `<property name="Icon">` in `Supervertaler.Trados.plugin.xml` are *resource names*, resolved against `Supervertaler.Trados.plugin.resources`. Both places have to agree, the same way keyboard shortcuts do.
  - An SDK-style project **cannot** compile images into a `.resx`: `GenerateResource` fails with MSB3823/MSB3822 unless you set `GenerateResourceUsePreserializedResources` and reference `System.Resources.Extensions`. Do not take that route. The preserialized format needs that assembly loadable *when the resource is read*, which Studio does during plugin discovery - possibly before `AppInitializer` registers its `AssemblyResolve` hook. The failure mode is the plugin not loading, for every user, in exchange for an icon.
  - **The resources must be `System.Drawing.Icon`, from `.ico` files - never `Bitmap` from `.png`.** `Sdl.Desktop.Platform`'s `AbstractViewPart.Icon` is declared `System.Drawing.Icon`, and so is every one of Studio's own `ImageResources.*_Icon`. A bundle holding `Bitmap`s reads back perfectly outside Studio and then **kills the editor**: `NullReferenceException` in `TranslatableDocumentViewPart.GetControl()`, deep inside Studio's own tab machinery, with our panes simply absent. Cost a crash and an orphaned licence seat on 2026-09-09. `tools/make_pane_icons.py` writes both a `.png` (to look at) and a multi-resolution `.ico` (16/24/32, what ships).
  - Instead, `tools/make_plugin_resources.ps1` writes the classic format with `System.Resources.ResourceWriter` under **Windows PowerShell** (which is .NET Framework 4.8). It must be `powershell.exe`, never `pwsh` - PowerShell 7 is .NET 8 and writes the new format, reintroducing the problem silently.
  - The csproj generates it into `Resources/generated/` (gitignored) before build, embeds it with `LogicalName`, and copies it beside the DLL. Generating into `obj/` did not survive the build; do not move it back.
  - `PluginResources.resx` is kept as documentation only and is `Remove`d from `EmbeddedResource`. To change an icon or the plugin name, edit the **script**.
- **Studio validates a plugin's assembly references against a public-API whitelist, and refuses to load the plugin on any miss.** `Sdl.FileTypeSupport.Framework.Implementation.dll` is NOT public: a compile-time `<Reference>` to it produced *"Cannot load the plug-in … Assembly reference is not public"* at startup and the plugin did not load at all (2026-09-13, #132). The validator checks the manifest's references, not what runs — the assembly is loaded in Studio's process regardless — so a concrete type from it (e.g. `DocumentItemFactory`) is reached by name at runtime with `Activator.CreateInstance`, and never referenced. Before adding any `Sdl.*` reference, check it is one the existing csproj already uses or an `*Api` assembly.
- **Trados must be fully closed** before running `bash build.sh` – it locks plugin files and skips re-extraction if `Unpacked/Supervertaler.Trados/` is non-empty. `build.sh` detects this via `tasklist.exe` and aborts.
- `build.sh` wipes `%LocalAppData%\Trados\...\Plugins\Unpacked\Supervertaler for Trados\` before deploying so Trados re-extracts cleanly on next start. It also removes any leftover spaced-name `.sdlplugin` and Unpacked folder from `%AppData%\Trados\...\Plugins\` (the deploy target before v4.19.25) so `HandlePendingUpdate` doesn't pick the stale Roaming copy.
- `.sdlplugin` is OPC (Open Packaging Convention), like `.docx`. Requires `[Content_Types].xml` and `_rels/` entries – plain ZIP will silently fail to load.

---

## Ad-hoc PowerShell tests: use `-File`, never a long inline `-Command`

- **Windows Defender silently kills long inline PowerShell that reflectively loads the built plugin.** The signature is `Trojan:Win32/ClickFix.IIN!MTB`, and it is a false positive — but the process is terminated *before it runs*, so the caller gets empty output rather than an error. That reads like "the method returned nothing", i.e. a code bug, and sends you debugging the wrong thing. It killed the figures smoke test four times in 93 seconds on 2026-09-07 (23:33–23:35), and had been doing it since at least 1 September.
  - The heuristic matches the *shape* of a ClickFix payload: `powershell -NoProfile -ExecutionPolicy Bypass -Command` plus a long inline script, `[Reflection.Assembly]::LoadFrom`, then `GetMethod(...).Invoke(...)`, launched from Git's `bash.exe` via `eval`. Every ingredient is innocent here; the silhouette is not.
  - **Fix: write the script to a file under `.dev/` and run `powershell -NoProfile -File ".dev\<name>.ps1"`.** Verified to run clean with real-time protection fully on — the heuristic keys on the inline command-line string, and `-File` presents none. Do *not* add a Defender exclusion for the Dev tree; it needs admin and trades real protection for a cosmetic problem.
  - **The trigger is the COMMAND LINE, not PowerShell.** Confirmed again on 2026-09-12 13:07: the script was already being run with `-File` and ran clean, but Defender killed the `bash.exe` that WROTE it, because the heredoc put the whole PowerShell body - `LoadFrom` and all - onto bash's own command line. Same silhouette, no PowerShell process involved. So `cat > .dev/x.ps1 <<'EOF'` is not a safe way to create these scripts. **Write them with a file-writing tool instead**, which presents no command line at all; keep heredocs for short, ordinary shell work.
  - **Second symptom to recognise: `EPERM: operation not permitted, uv_spawn 'bash.exe'`.** The documented symptom is empty output from a killed process; this is the other one, and it appears when Defender terminates bash as it starts. Both mean "look at Protection history", not "retry" and not "the code returned nothing". On 2026-09-12 it was read as a transient and worked around by accident.
  - `.dev/` is gitignored. These scripts hardcode real client document paths, and **this repo is public** — never move one to a tracked location. See *Confidentiality* above.
- **Two traps when moving an inline block into a script file:**
  - `$args` is the automatic script-argument array inside a `-File` script. The inline version assigned straight over it. Name the array something else (`$rfArgs`) — several `FiguresFile` methods write back through it and it is read again after `Invoke`.
  - `New-Object "System.Collections.Generic.HashSet[string]"` inline in an argument array hands `Invoke` a `PSObject` wrapper that will not convert to `ISet<string>`. Build it as its own typed variable: `[System.Collections.Generic.HashSet[string]]::new()`.
- **Loading the plugin outside Studio needs an `AssemblyResolve` hook.** `Sdl.Core.PluginFramework` and friends live in `C:\Program Files (x86)\Trados\Trados Studio\Studio18`, not next to the build output, and nothing resolves them outside Studio's own process. `.dev/figures-smoke.ps1` has a working hook to copy.

---

## Release channels (GitHub vs RWS App Store)

Two channels with **different semantics – do not mirror one onto the other.** `CHANGELOG.md` is the single source of truth both draw from.

**Single-channel distribution (from 2026-08-02): the plugin binary ships ONLY through the RWS App Store.** GitHub releases carry the notes, the tag, and the MCP server assets – never the `.sdlplugin`.

| | **GitHub releases** | **RWS App Store** |
|---|---|---|
| Tracks | **builds** | **approvals** |
| Mutability | immutable, append-only, **never deleted** | rolling – delete the unapproved one and re-upload a bigger cumulative one as needed |
| Changelog baseline | the **previous GitHub release tag** (auto via `gh`) | the last **published** App Store version (passed manually) |
| Carries the plugin? | **No** – notes + MCP assets only | **yes** – the signed `.sdlplugin`, the only channel that does |

Rules:
- **Never delete a GitHub release.** The App Store delete/re-upload dance stays entirely on the App Store side and never touches a GitHub release.
- **Cut a GitHub release** whenever you submit to the App Store **plus** for any urgent build a user is actively waiting on. Tag = the exact built version.
- **Submit to the App Store once a release is ready and live-tested, on Michael's word – there is no fixed day.** RWS reviews on weekdays, Fridays included: 203 was uploaded on Thursday 29 Oct 2026 at about 23:15 and published on Friday 30 Oct. RWS does not review at weekends, so a build that is ready on Friday evening gains nothing by going in before Sunday night and can take that weekend's fixes. Until 30 Oct 2026 this rule said "late on Sunday", on the belief that nothing submitted before Monday was looked at any sooner; 203 showed that was wrong, and waiting for Sunday cost every mid-week release days of review time.
- **Never attach the plugin to a GitHub release.** Landed in **18.20.156** (2026-08-02), reversing the "attach both zips" policy that ran from v4.20.45 to 18.20.155, for three reasons – recorded in the 20.156 changelog entry and `tools/github_release.py`'s docstring: App Store builds are RWS-signed and GitHub ones were not, so every Studio start nagged about an "unsigned plug-in"; the in-plugin update check queries the App Store catalogue, so a GitHub installer ran a build *newer* than the catalogue and was silently never told about updates again; and 67 releases predating the v4.20.34 trial anchor were still downloadable, any of which could reset the 14-day trial indefinitely. Those old assets were deleted on 2026-08-02.
- **The MCP assets MUST stay attached.** The plugin's *Settings → AI Settings → Connect AI assistant…* dialog points users at `/releases/latest` for the `.mcpb`, so a release without it leaves that button pointing at nothing. `github_release.py` hard-fails rather than release without it (`--no-mcpb` overrides).
- **Pre-approval hand-offs go direct, not public.** For a user who needs a fix before it clears App Store review, share the built zip privately (e.g. an expiring Drive link) and keep that folder empty between hand-offs – a standing public link recreates exactly the problem above.
  - **The file inside each zip carries the App Store's name, `Supervertaler for Trados.sdlplugin`, for all three Studios** (`HANDOFF_SDL_NAME` in `tools/github_release.py`, from 16 Oct 2026). Under build.sh's `(Studio 2026)` / `(Studio 2022)` name a hand-off unpacked BESIDE an App Store install of the same Studio, before or after it: two packages declaring the same PlugInName, the 20.34 startup crash. Each zip holds one Studio's build, so the shared name cannot clash. `.dev/update-signed-copy-test.ps1` checks it.
  - **From 201 the plugin offers the signed copy of its own version.** A hand-off is unsigned (Studio warns at every start) and used to stay so until the NEXT release, because an equal catalogue version was never offered. `UpdateChecker.Classify` now returns `SignedCopy` when the catalogue has the running version and the running package has no OPC signature (`IsSignedPackage`: RWS adds `package/services/digital-signature/…`, build.sh adds nothing); Install Update writes over the running package in place. Builds from before 201 do not have this.
- **The zips are still built** (`dist/`), just not attached: `build.sh` relies on it and they are what gets hand-shared above.
- **Why zips, not bare `.sdlplugin`, when sharing:** any transport that rewrites spaces in the filename – GitHub Releases turns `Supervertaler for Trados.sdlplugin` into `Supervertaler.for.Trados.sdlplugin` – breaks Trados, which extracts to `Unpacked/<sdlplugin-filename-without-extension>/` and matches the manifest `<PlugInName>`; a dotted name reintroduces the duplicate-package crash. The hyphenated zip preserves the inner filename, which is the App Store's own name (see the hand-off bullet). The `.sdlplugin` names in `dist/` and `RWS AppStore/` are **load-bearing – never rename them.**
- **The App Store renames the file too, and differently.** You upload `Supervertaler for Trados (Studio 2026).sdlplugin`; RWS serves it as `Supervertaler for Trados.sdlplugin`, stripping the suffix to match the listing name. Since Studio extracts to `Unpacked/<filename-without-extension>/`, the SAME build unpacks under two different names depending on where it came from – `Supervertaler for Trados` from the App Store, `Supervertaler for Trados (Studio 2026)` from `build.sh`. Confirmed by installing from the store and watching the folders (2026-08-30).
  - This is why `build.sh` sweeps **every** `Supervertaler*` package and unpacked folder rather than only the name it installs under. Before that, running it on a machine with an App Store install left both packages side by side, each declaring `PlugInName` "Supervertaler for Trados" – two copies of one plugin loaded at once, which is the startup crash recorded in the 20.34 changelog. This machine was one `build.sh` run away from it.
  - So: never assume the installed filename. Anything that cleans up, detects or compares installs has to match on the prefix, not on a literal name.

Tooling:
- `build.sh` calls `python tools/github_release.py --zip-only` after building, producing `Supervertaler-for-Trados-Studio-2024.zip` and `Supervertaler-for-Trados-Studio-2026.zip` in `dist/`, plus `Supervertaler-for-Trados-Studio-2022.zip` when Studio 2022 is installed on the build machine (`build.sh` skips the 2022 build otherwise; it ships from 18.20.199 / 17.20.199 on). **It does NOT copy anything into `RWS AppStore/`** – `appstore_release.py` stages the `.sdlplugin` files itself (three, with the Studio 2022 build), from the same `dist/` copies it takes the notes' checksums from, in the same run. That is deliberate and load-bearing: build.sh used to mirror on every build, so ordinary development after a staging silently replaced the binaries while the notes went on describing the old ones. It drifted twice in one working day before the staging moved. Never restore the mirror to build.sh; if you need the staged files refreshed, re-run `appstore_release.py`, which rewrites the notes to match. **The App Store Manager form takes the `.sdlplugin`, not the zip** — so the mirror is deliberately the bare plugin, and the zips stay in `dist/`. The zip rule in the next section is about *transports that rewrite filenames*; a web upload form is not one, so do not "fix" this by mirroring zips across.
- `python tools/github_release.py --create` auto-detects the last GitHub tag, extracts the `CHANGELOG.md` delta since it, writes `release-body-v<ver>.md` (App Store install preamble + MCP asset table + links), builds the `.mcpb`, and runs `gh release create v<ver>` with the two MCP assets attached. Run without `--create` for a dry run; `--since <ver>` overrides the baseline.
- **`git push` the release commit BEFORE `--create`.** `gh release create` tags whatever the *remote's* default branch points at, not your local HEAD — so an unpushed commit gets a release whose notes describe changes the tagged tree does not contain, silently and with no warning from either tool. Happened on v18.20.173. Recovering means pushing and then moving the ref (`gh api --method PATCH repos/.../git/refs/tags/<tag> -f sha=<commit> -F force=true`) — move the tag, never delete the release.
- **Bump the version straight after a release** (`python bump_version.py 20.<next>`), not at the next one. Development builds then always carry a number ahead of the App Store, so the update check never takes one for an early copy of a published version and offers to replace it with the signed copy (see the hand-off bullet). Started with 201 on 16 Oct 2026.
- It titles the release with the bare tag; recent convention is a descriptive title (`v18.20.159 / 19.20.159 – <headline changes>`), set afterwards with `gh release edit <tag> --title "…"`.
- **Keep a `CHANGELOG.md` entry short: a bold headline, then at most three or four sentences (aim for 60 words, headline included 80).** The headline is one sentence that says what changed for the user; the website changelog page shows only the headlines and folds the rest under them, so the headline must stand on its own. The body says what the user will notice, where it is, and any exception that affects them. The story of the old behaviour, the mechanics and the edge cases belong in Help, not here. (Michael, 17 Nov 2026: entries had grown to 150 words on average and a release to several thousand; nobody reads that.)
- **Mark a flagship feature with a leading `★` on its `CHANGELOG.md` bullet.** The App Store changelog is made of the bold headlines of the starred bullets and nothing else (see the next point), so a release's stars decide what an App Store reader sees. Use them sparingly, one to three a release. A release with none shows its first three headlines instead. Only the App Store notes read the marker; GitHub release bodies ignore it.
- `python tools/appstore_release.py <last_published_version>` generates the App Store notes from its own (published-version) baseline, into `RWS AppStore/release_notes_v<ver>.md`, including every build's version number, min/max Studio versions and SHA-256 checksum (Studio 2022, 2024 and 2026; three App Store uploads). **The Changelog part is short on purpose:** one line per starred headline, one "Also: 5 more additions, 1 change and 26 more fixes." line, and a link to the release on supervertaler.com/changelog/trados/ (`#v<ver>`, or `?since=<ver>` for several releases). In October 2026 RWS QA traced the App Store platform's slowness for this app to the Changelog tab's volume and formatting (201's full notes were 30 KB); the website has the full text. Do not put the full changelog back. The counts come from the `### Added/Changed/Fixed` headings in `CHANGELOG.md`, so a miscategorised bullet is counted in the wrong group.

---

## Confidentiality: never use real client names in examples

**Use `Acme` for a client and `PROJ-001` for a case or job reference.** Real customer
names and case numbers must not appear in anything that leaves this machine – docs,
`CHANGELOG.md`, App Store release notes, GitHub issues and comments, commit messages,
design notes under `docs/design/`, or source comments.

The work here is patent and legal translation under confidentiality, and the examples
read exactly as well with a placeholder. This is not hypothetical: on 2026-08-25 a
client name was found on the public docs site, and the sweep that followed found it in
four docs pages, the changelog, three App Store release-note files, four source files,
several design notes, a published GitHub release body and two issue comments. It had
been public since roughly v18.20.153.

**The trap is real project output.** With a project open, its name appears in
`bridge.log`, in the handshake files under `trados/runtime/`, and in any MCP tool
result. Pasting a real session's output into an issue, a changelog entry or a doc is
how it happened – substitute before writing, not after. Treat anything matching
`XXXX-000-XX-XX` as identifying.

## Naming conventions

- **Plugin name**: "Supervertaler for Trados" (visible in Trados docking header and plugin manager)
- **Terminology panel name**: "TermLens" (tab label inside the ViewPart – kept as the feature name)
- **Action IDs**: Prefixed with `TermLens_` for terminology-related actions (e.g. `TermLens_AddTerm`, `TermLens_TermPicker`); do NOT rename these – users may have custom shortcut overrides
- **Class names**: TermLens-prefixed classes (`TermLensEditorViewPart`, `TermLensControl`, etc.) are the terminology feature; future AI classes will use different naming
- **Settings auto-migrate** from old `%LocalAppData%\TermLens\` to `%LocalAppData%\Supervertaler.Trados\` on first run

---

## SQLite / WAL notes

- `supervertaler.db` uses WAL mode (Write-Ahead Log). Leftover `.db-wal` / `.db-shm` files after non-clean Supervertaler shutdown are harmless – SQLite replays the WAL on next open.
- **A commit changes `supervertaler.db-wal`, not `supervertaler.db`.** The main file changes only at a checkpoint, and with any connection held open (Microsoft.Data.Sqlite pools them) that can be hours later. Anything that watches the file for changes must watch the `-wal` too (TermLens's watcher does since 18.20.205; before, it heard nothing). Not the `-shm`: every read writes to it.
- Connection string uses `SqliteConnectionStringBuilder` with `Mode = SqliteOpenMode.ReadOnly` – safe for concurrent access while Supervertaler has the DB open.

---

## Term add/edit/delete: incremental index updates

The quick-add actions (Alt+Down, Alt+Up) and right-click edit/delete use **incremental in-memory index updates** instead of reloading the entire database:

- **`TermMatcher.AddEntry(TermEntry)`** – inserts one entry into `_termIndex` under both the lowercase key and stripped-punctuation variant. O(1).
- **`TermMatcher.RemoveEntry(long termId)`** – removes entries by ID from all keys.
- **`TermbaseReader.InsertTermBatch()`** – inserts into multiple write termbases in a single SQLite connection + transaction, instead of one connection per termbase.
- **`NotifyTermInserted(List<TermEntry>)`** – adds entries to the index and refreshes the UI. No settings reload, no DB reload.
- **`NotifyTermDeleted(long termId)`** – removes from index and refreshes.
- **`NotifyTermAdded()`** – the full refresh: the ↻ button, F5, the settings dialog's termbase toggles, bulk Termbase Editor operations (direction swap, merge). Re-reads the settings on the calling thread, then `RequestTermbaseReload(ReloadKind.Full)` and returns. Until 18.20.205 it reloaded everything ON THE UI THREAD (a minute of "Not Responding" on a real project). Still the heavy option: never call it after an edit.
- **`NotifyTermsImported()`** – after a bulk write in this process (MCP `import_project_termbase`): the settings step of `NotifyTermAdded`, then ONE background reload (`RequestTermbaseReload(ReloadKind.Terms)`).
- **`NotifyTermsEdited(ids)`** – after terms are written (Term Entry Editor Save, Termbase Editor cell edit / new row / bulk non-translatables, and the MCP bridge's add_term / update_term / delete_term). Re-reads just those rows through `TermbaseReader.LoadAllTerms(..., onlyTermIds: ids)` – the same code a full load runs, so they come back turned, hydrated and keyed identically – and swaps them in with `TermMatcher.ReplaceEntries`. ~10 ms where the full reload took seconds. Refreshes the DB snapshot so the file watcher does not reload again; falls back to `ReloadAllInBackground()` (never the UI thread) on failure or above 500 ids. Do NOT hand-build `TermEntry` objects for the index: add mode does (`SavedEntry`) and already drifts from `LoadAllTerms` (it sets `CaseSensitive = false`). The MCP bridge did until 18.20.205, in the termbase's STORED direction, so on a termbase pointing the other way from the project its new and edited terms were indexed under the wrong word and showed only after ↻.

The Term Entry Editor in edit mode writes only entries whose state differs from how they were shown (`SavedTermIds`; empty after an unchanged Save) and, in the multi-entry dialog, every changed entry, not just the one on screen. Callers pass the dialog to `TermLensEditorViewPart.ApplyEditorOutcome(dlg, result)`. It fills its fields from `TermbaseReader.GetTermById` and writes **every** field back through `UpdateTerm`, so a column `GetTermById` does not select is a column every Save wipes – that is how abbreviations, URL and project were erased from v4.19.25 to 18.20.200. Add a field to both, or to neither.

### Full loads: one background path (18.20.205)

Every full load of the Supervertaler terms – start-up, a document from another project (`ApplyProjectSettingsFromDocument`), ↻ / F5 / `NotifyTermAdded`, a settings change, `NotifyTermsImported`, the DB file watcher – goes through `TermLensEditorViewPart.RequestTermbaseReload(ReloadKind)`. There is no synchronous load any more; do not add one.

- **Reads on a pool thread, swaps on the UI thread.** `TermLensControl.ReadTermbase` reads on a connection of its own; `SwapInTermbase` (UI thread) puts the index in (`TermMatcher.ReplaceSupervertalerEntries`, MultiTerm entries kept), takes over the read's open reader for `RefreshTermsInIndex`, and sets the status line. ~10 ms at 40k terms.
- **Inputs are taken on the UI thread and checked again at the swap** (`TermbaseLoadInputs`: database path, Read ticks, case setting, document source language). A read whose inputs changed meanwhile (document from another project, Read tick) is not swapped in but read again; so is one an own edit overtook (`TermMatcher.Version`). Five refusals in a row: it gives up until the next request.
- **Requests coalesce.** Never two at once; one asked while another runs waits as `_termReloadPending` (the largest kind wins: `IfChanged` < `Terms` < `Full`), and a read takes over everything still waiting when it takes its inputs. `IfChanged` (the watcher) first compares the DB snapshot, so a change the running read already saw costs nothing.
- **Failures keep the terms shown**: no database found, a file that will not open ("Failed to open termbase"), a read that throws ("Failed to load termbase"). A writer holding a rollback-journal DB just makes the pool thread wait (Microsoft.Data.Sqlite retries a busy database for up to 30 s); in WAL mode readers never wait for Workbench.
- **`Full` also reloads the MultiTerm termbases on the pool thread.** Their index changes (`ClearMultiTermEntries`, `MergeMultiTermEntries`) are marshalled with `UiThread.Invoke`. `OnActiveDocumentChanged` still reloads them on the UI thread itself.
- **Language names are slow to parse.** `LanguageUtils.CompareTermbaseDirection` (via `ShortenLanguageName`) handles Studio's "Dutch (Netherlands)" with a failed `CultureInfo` lookup, ~0.07 ms (4 ms before the country table was cached). `LoadAllTerms` resolves it once per termbase; it did it per row until 18.20.205, which was the 53 s project load. Never call it per term.
- Test: `tools\termbase_load_test.ps1` (speed and orientation, the reload's threading, coalescing and failure modes).

---

## Non-translatable terms

Terms can be marked as **non-translatable** (brand names, product codes, abbreviations that stay the same across languages). These are stored with `is_nontranslatable = 1` in the `termbase_terms` table and `TargetTerm = SourceTerm`.

- **Visual**: Non-translatable chips render with a **light yellow background** (`#FFF3D0`). Color precedence: non-translatable (yellow) > project (pink) > regular (blue).
- **Keyboard shortcut**: `Ctrl+Alt+N` – quick-adds the selected source text as non-translatable to all Write termbases (target is set to source automatically). Only requires source text selected.
- **Right-click menu**: "Mark as Non-Translatable" / "Mark as Translatable" toggle on any term chip. Uses `TermbaseReader.SetNonTranslatable()` for a lightweight DB update.
- **Add Term dialog**: "Non-translatable" checkbox auto-fills target = source and makes target read-only when checked. Pre-populates from `TermEntry.IsNonTranslatable` in edit mode.
- **Alt+digit insertion**: Works unchanged – inserts `TargetTerm` which equals `SourceTerm` for non-translatables.
- **TermLens popup** (Ctrl tap) and **TermPicker** (Alt+P): Show yellow background for non-translatable matches. (Both keys had moved: Ctrl+Alt+G became the AutoTagger, and TermPicker left Ctrl+Shift+P in 20.135.)
- **Termbase Editor**: "NT" checkbox column for toggling per-term.
- **DB migration**: `MigrateSchema()` uses `PRAGMA table_info` to detect the column and `ALTER TABLE ADD COLUMN` if missing. Called from `Open()` (via `HasColumn`) and all static write methods. Idempotent and backward-compatible with older Supervertaler databases.
- **Action ID**: `TermLens_QuickAddNonTranslatable` – do NOT rename (users may have custom shortcut overrides).

---

## License

Source-available license (not MIT). Source code viewable/forkable for personal use, but binary redistribution (.sdlplugin) restricted to copyright holder. Pre-built binaries available at supervertaler.com.

---

## Monetization

- Source code is open on GitHub (source-available license)
- 14-day free trial (no credit card required), full feature access
- Single paid tier: **Supervertaler for Trados** – €20/month or €200/year (all features)
- Payment platform: Lemon Squeezy (handles EU VAT)
- License key validation: key entered in plugin settings, validated against Lemon Squeezy API
- Annual plans include 2 months free (equivalent discount)
- Legacy: old TermLens (€10) and Assistant (€15) variant names from Lemon Squeezy are still accepted and grant full access

### Institutions that cannot buy a subscription (universities)

- **There is no perpetual licence.** The plugin has to follow Trados Studio and the model providers, so a one-off price would commit to unpaid updates for good.
- **The arrangement instead is a fixed-term licence paid once by invoice.** Michael invoices the institution directly, it pays by bank transfer, and he issues a licence key set to expire on a fixed date. Nothing renews by itself; the institution orders again if it wants another term. One German university customer is already on this (the name is not written here: this repo is public, see *Confidentiality*). A second German university asked for three licences on 13 Nov 2026 and was offered the same, at the list price of €200 per licence per year.
- **Such a key needs no plugin change.** Core accepts any key the licence server says was issued by the Supervertaler store, whatever product or variant it belongs to, and treats an expired one like a lapsed subscription (`core/src/SupervertalerLicence.cs`, read at core 4f36377).
- **An activation is one computer and Windows account**, so set the key's activation limit to the number of users, or issue one key per user.
- **Say in the quotation that AI usage is not included**: the institution needs its own API key or a local or institutionally hosted model.

---

## Planned features

### AI Chat Assistant (implemented)

The AI Assistant is a separate dockable ViewPart (`AiAssistantViewPart` + `AiAssistantControl`) registered in `plugin.xml`. Key implementation details:

- **Separate dockable ViewPart** – fully native Trados dockable panel. Users can dock it right, bottom, floating, or on a second monitor. Position/size persists across sessions automatically.
- **The "AI Assistant" tab is a launcher** – shows an "Open AI Assistant" button that activates the dockable panel.
- **Project-aware context** – the assistant has access to: current segment (source + target), termbase terms (filterable per-termbase via AI Context settings), TM fuzzy matches (toggleable), and the active memory bank (see below).
- **Multimodal image support** – users can paste (Ctrl+V), drag-drop, or browse images. Each provider uses its native vision API format (OpenAI content arrays, Claude image blocks, Gemini inline_data, Ollama images array).
- **Markdown rendering** – `MarkdownToRtf` converts LLM markdown output to RTF for display in `ChatBubble` RichTextBox controls.
- **Apply to target** – right-click assistant responses to insert text into the active Trados segment.
- **AI Context control** – `AiSettings.DisabledAiTermbaseIds` filters which termbases contribute terms to prompts; `AiSettings.IncludeTmMatches` toggles TM match injection into the system prompt.

### SuperMemory / multi-bank support (implemented)

**SuperMemory** is the user-facing brand name for the self-organising translation knowledge base system (chat banners, Reports tab labels, help menu, marketing copy all use this). **Memory banks** are the individual containers within SuperMemory – self-contained folders, one per client/domain/project, that the user can switch between. The two-level terminology matches how Gmail uses "Gmail" for the product and "inbox" for the container, or Obsidian uses "Obsidian" for the product and "vault" for the container.

Memory banks are stored as interlinked Markdown files under `<Root>/memory-banks/<bank-name>/`. They share the exact on-disk layout (including the seven-folder skeleton: `00_INBOX`, `01_CLIENTS`, `02_TERMINOLOGY`, `03_DOMAINS`, `04_STYLE`, `05_INDICES`, `06_TEMPLATES`) with the Python Supervertaler Assistant, so banks created in either product are immediately visible to the other.

- **Multiple banks** – users can keep several banks side by side (one per client, per domain, or per language pair). The active bank is persisted in `AiSettings.ActiveMemoryBankName` and survives Trados restarts.
- **Toolbar dropdown** – the `SuperMemoryToolbar` Memory Bank combo lists every bank under `<Root>/memory-banks/` (via `UserDataPath.ListMemoryBanks()`) with the active one selected. Switching is immediate: `AiAssistantViewPart.OnMemoryBankChanged` persists the new bank, invalidates the cached `MemoryBankReader`, restarts the inbox watcher, and drops a confirmation banner into the chat.
- **Create from the dropdown** – the last entry in the combo is a `"+ New memory bank…"` sentinel. Selecting it reverts the combo to the previously active bank (via the `_lastRealSelection` tracker) and fires a `NewMemoryBankRequested` event. `AiAssistantViewPart.OnNewMemoryBankRequested` shows a small modal dialog with a live sanitisation preview, calls `UserDataPath.TryCreateMemoryBank`, and reuses `OnMemoryBankChanged` to switch to the new bank.
- **Sanitisation rules** – `UserDataPath.SanitizeBankName` mirrors the Python assistant's `sanitise_bank_name` exactly: lowercase, whitespace → hyphen, strip anything outside `[a-z0-9-_]`, trim leading/trailing separators. Names are filesystem identifiers, not display labels.
- **Legacy migration** – `UserDataPath.TryMigrateLegacySingleBank` moves pre-multi-bank `<Root>/memory-bank/` or `<Root>/supermemory/` folders into the new layout on first run, surfaced via a first-run dialog.
- **The Library tab** (Settings → Library, formerly “Prompts”) shows every bank and its files under a `SuperMemory` node, below the prompt folders – foundation, then tasks, then knowledge. Files render as Markdown, read-only; **Edit** opens `BankFileEditorDialog`. Right-click a bank for **Set as active / Rename / Delete / Open bank folder**. See `docs/design/library-tab.md`.
- **Renaming or deleting a bank must release our own handles first.** `StartInboxWatcher` puts a `FileSystemWatcher` on the ACTIVE bank's `reference/` folder, and Windows will not rename a folder above an open handle – so renaming the active bank failed with “Access to the path is denied” and blamed Obsidian. Bracket the move with `AiAssistantViewPart.ReleaseMemoryBankHandles()` / `ReacquireMemoryBankHandles()`, in a `finally`.
- **Renaming the active bank must carry `AiSettings.ActiveMemoryBankName` across.** It stores a NAME, and the reader treats a missing bank as an empty one – so without this SuperMemory contributes nothing to every prompt, silently. Deleting the active bank is refused outright rather than switching away from it.
- **Deleted banks are moved to `memory-banks/.trash/<name>-<timestamp>`**, not deleted. `ListMemoryBanks` skips dot-prefixed folders, so a bank vanishes from every list while staying restorable by renaming the folder back. `_shared` can be neither renamed nor deleted: the reader loads it by that exact name.
- **Write bank files through core's `BankFileStore`, never `File.Write*`.** The banks disagree on line endings – most files are CRLF, many are LF-only – so writing back whatever WinForms or `File.WriteAllLines` produced rewrites every line and turns a one-word edit into a whole-file diff in Obsidian and git (Quick Add did exactly that until 199). `BankFileStore` keeps each file's endings, final newline and BOM, checks a content-hash version so an Obsidian, colleague or memoQ edit is never clobbered, keeps one `.bak` per file in `<data folder>\backups\memory-banks\` (never in the bank or team folder), and writes through `AtomicFile`. The MCP write tools (`read_supermemory_file`, `write_supermemory_file`, `update_supermemory_section`, `append_terminology_row`), Quick Add and `BankFileEditorDialog` all use it; `ForAgent()` also refuses writes while the team folder is unreachable. `reference/` notes (Quick Add's raw note, `get_tracked_changes(save=true)`) are new files and still written directly.

### Context composition (open design question)

Memory banks are **one of several context sources** the assistant consults, alongside termbases, TM matches, document content, and segment metadata. The docs framing ("replaces traditional TM/TB") was a marketing simplification that got rewritten in Step 6 – memory banks complement the other sources, they do not replace them. Whether stacking all sources at once is additive or noisy is an open question that needs empirical testing with real projects. See `notes/multi-bank-context-composition.md` for the memo.
