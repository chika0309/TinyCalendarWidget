# Calendar Widget (Windows) - SPEC v0.3 2026-12-16（決定済み）

## Goal
Lightweight, low-memory resident Windows 11 desktop calendar widget.
Read-only Google Calendar display. No event creation/editing.

## Tech
- C# / WPF / .NET 8 framework-dependent, no Chromium/WebView, no heavy NuGet (raw HttpClient for Google REST)
- Tray resident, single instance

## Decided 2026-12-16 by user
1. Display mode: desktop-embedded （貼り付け型, WorkerW)
2. Week start: Sunday. Sat blue, Sun/holidays red. Holidays fetched from net (holidays-jp API, yearly cache)
3. Overnight / multi-day events: show ONLY on start date
4. Multi-account: per-account tokens, DPAPI-encrypted; one account expiring does not hide others, shows re-login notice
5. Lightweight rules accepted: auto refresh 30 min default + manual, fetch visible range only, offline cache, framework-dependent runtime
6. Transparency accepted: opacity slider, fully transparent possible, text shadow, click-through toggle

## Display
- Calendar grid only in v1. List/agenda = later.
- Range: 2 weeks / 4 weeks selectable, anchor = Sunday of current week
- Per-calendar color: user override over Google color

## Google
- Multiple accounts, multiple calendars per account, show/hide per calendar
- OAuth loopback + PKCE, read-only scope, user supplies own OAuth client id/secret
- OAuth project must be published to production (else refresh token expires in 7 days)

## Later
- List/agenda view

## v0.2 additions (2026-12-16 user request)
- iCal feeds: in addition to OAuth (kept as-is), fetch specific calendars via iCal URL.
  Settings per feed: name / URL (DPAPI-encrypted, it is a secret address) / color / visible.
  Parser: VEVENT, all-day & TZID & UTC, RRULE expansion (daily/weekly/monthly/yearly + EXDATE) for visible range only.
- Day cell: date number + marker (dot + count) when events exist; below, "HH:mm title" lines, tail cut by cell width is OK.
- Click a day cell: detail window listing all events of that day (read-only).
