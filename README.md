# German Palette

A blazing-fast, borderless Windows floating command palette (PowerToys Run / Raycast style) for **German ↔ English translation** and **German text proofing**, powered by a 3-tier parallel speed pipeline and Google Gemini.

## Hotkeys & Shortcuts

| Shortcut | Action |
| :--- | :--- |
| **`Alt + M`** | Open / toggle **Translator Palette** |
| **`Alt + N`** | Open / toggle **German Proofing Palette** (own separate history) |
| **`Enter`** | Translate / Proofread (press `Enter` a second time to copy result) |
| **`Tab`** or **`↓`** | Toggle in-palette History (`RECENT TRANSLATIONS` / `RECENT PROOFINGS`) |
| **`Esc`** | Silently dismiss palette |
| **`Ctrl + S`** | Open Settings (API Key, editable model picker, live parallel **`Auto-Benchmark`**) |
| **`Ctrl + Backspace`** | Delete whole word |

## Architecture & Highlights

- **3-Tier Parallel Speed Pipeline**:
  - **Tier 0 (< 0.5 ms)**: Zero-RAM indexed SQLite offline dictionary (`342k+` entries via Windows native `winsqlite3.dll`) + in-memory cache.
  - **Tier 1 (~35–80 ms)**: Warm keep-alive NMT sentence preview + automatic 0.1 ms German gender/article/plural enrichment.
  - **Tier 2 (~315–750 ms)**: 650 ms hedged SSE streaming with Gemini Flash-Lite (`gemini-3.5-flash-lite` → `gemini-flash-lite-latest` → `gemini-3.6-flash`), progressive field-by-field bubble rendering, and non-blocking request cancellation.
- **250 ms Speculative Typing-Pause Prefetch**: Silently prefetches free local SQLite / NMT previews after a brief pause while typing (zero Gemini tokens spent until you press `Enter`).
- **Rich German Grammar Context**:
  - Gender-colored articles & pills: 🔵 **`DER • MASCULINE`**, 🔴 **`DIE • FEMININE`**, 🟢 **`DAS • NEUTER`**, 🟣 **`PLURAL`**.
  - Noun grammar tips always include nominative article, **genitive singular** (`des ...` / `der ...`), and plural formation.
  - Verb conjugation chains, preposition/case governance, synonyms/alternatives, and 2 distinct bilingual examples.
  - Full-sentence mode translates entire sentences naturally instead of collapsing to keywords.
- **Dedicated Proofing Palette (`Alt + N`)**:
  - Corrects German grammar, cases, word order (V2 / subordinate clauses), spelling, and naturalness.
  - Shows an **English Translation** bubble of what you actually wrote so you can verify you conveyed what you meant, plus itemized rule corrections, practical advice, and native phrasing suggestions.
- **Per-Monitor High-DPI Scaling**: Razor-sharp vector rendering across 100%–300%+ displays and mixed-DPI multi-monitor setups.
- **Future-Proof Model Discovery**: Live `/v1beta/models` discovery, automatic `thinkingConfig` compatibility fallback, editable model selector, and parallel **`Auto-Benchmark`** button in Settings (`Ctrl + S`).

## Download & Setup

1. Grab `GermanPalette.exe` (and optionally `offline_dictionary.db` in the same folder for instant offline word lookups) from **[GitHub Releases](../../releases)**.
2. Run `GermanPalette.exe`.
3. Press **`Ctrl + S`** and enter your free Google Gemini API key from [Google AI Studio](https://aistudio.google.com/apikey).

## Build From Source (Windows)

Requires only the built-in Windows .NET Framework 4.x C# compiler (`csc.exe`) — no Visual Studio or SDK download needed:

```powershell
& "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" `
  /nologo /target:winexe `
  /out:GermanPalette.exe `
  /win32icon:app.ico `
  /r:System.dll,System.Drawing.dll,System.Windows.Forms.dll,System.Web.Extensions.dll,System.Core.dll `
  Program.cs
```
