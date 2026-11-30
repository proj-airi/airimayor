# Docked chat panel with an event-sourced transcript

Status: accepted

The chat UI is a docked right-side panel (RoadBuilder SidePanel shape), not a floating draggable window: it coexists with game panels at a fixed place instead of covering the 3D view. The panel hangs on `GameBottomRight` and renders through `Portal`, so it escapes the append-parent layout; the type lists bare `"Game"` as a legal hook, but that target clips the docked chrome. One `mods/bindings.ts` catalogs every C# binding; one pure `transcript.ts` reducer owns the message log — snapshots hydrate it on session switch, live events only append, so the two C# sources cannot diverge in the UI. Tool calls render as collapsible rows; start/done pairing relies on executor emission order, with the outcome color carried on the done event.

The mayor's replies use CommonMark with GitHub-style tables and task lists. Markdown-it parses the reply into tokens. The chat renders them with Cohtml-supported elements because native HTML tables, list markers, and checkboxes are unavailable. City map receipts can arrive between chunks of one reply and keep their own row while that reply continues. Raw HTML is displayed as text. HTTP and HTTPS links open in the browser on click, including image sources via their alt text.
