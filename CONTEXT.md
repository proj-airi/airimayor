# AIRI Mayor

The in-game AI mayor: a Gameface chat UI talks to a mayor that applies city work through the simulation thread. The default mayor runs in the game and uses an API key. An optional external mayor is a separate agent process.

## Language

### Runtime

**Runtime**:
The mayor's complete operating environment: chat, agent execution, city tools, permissions, the clock, and session lifetime.
_Avoid_: the built-in Harness alone, the shared agent module alone

**Harness**:
The agent execution machinery within the runtime: model calls, tool calls, conversation history, and background work.
_Avoid_: the complete city environment, chat UI, simulation-thread dispatch

**Agent**:
The city-bound runtime that continues the selected conversation and queues city tools onto the simulation thread. The built-in mayor runs in the game. An external mayor runs in the player's selected agent process.
_Avoid_: MCP client, apeira

**City history**:
The saves descended from a single start of a city.
_Avoid_: a city name, a save filename

**Conversation**:
The player's ongoing dialogue with mayors in one city history.
_Avoid_: an ACP session, one run of a mayor

**Conversation checkpoint**:
A saved position in a conversation's dialogue and the mayor state at that position.
_Avoid_: a city save, an exported transcript

**External mayor**:
An agent process the chat drives with prompt, cancel, and the update stream. City tools and city-working instructions are handed to that process. The player signs in to that agent outside the game.
_Avoid_: a second player chat, the built-in endpoint and API key, a guarantee that the agent cannot use its own non-city tools

**Built-in mayor**:
The mayor that runs inside the game using the player's selected model connection and the city's tools.
_Avoid_: an external agent, a particular model provider

**Model connection**:
The built-in mayor's saved provider and model choice, local credentials, and optional address, protocol and context overrides. Each provider has its own connection.
_Avoid_: external agent sign-in, a model list as the selected model, one shared key for all providers

**Model catalog**:
The directory of providers and models, including their supported interfaces, addresses and capabilities. A catalog entry describes an offering; access depends on the provider and the player's account.
_Avoid_: the city-tool catalog, a guarantee that every listed model is currently available

**Model-facing surface**:
The tools and text the model is allowed to call or see.
_Avoid_: HTTP route, backend handler, catalog row (those may exist without being model-facing); engine system and type names; HTTP routes in descriptions or result notes; loop jargon (autonomous continuation, on the surface)

**Mayor playbook**:
The city-building playbook baked into the system prompt (city building, utility networks, transit lines).
_Avoid_: engineering skills under `.agents/` or `~/.agents/`

**Traffic governance**:
The mayor's congestion loop over existing tools: a time advance plus fresh reads plus topology QA, mapped streets ranked by congestion or traffic volume, existing road writes, then `set_simulation` advance and re-measure.
_Avoid_: a new traffic tool, adding lanes to every local street, treating degree-1 dead ends as automatic errors

**Wait simulation**:
Reading and setting the simulation clock. `get_simulation` reads whether the city is paused and the current speed. `set_simulation` can advance in-game time and then restore the previous speed and pause, or pause the city immediately. The player owns the clock. An advance result is wait mechanics only: hours/completed/targetReached/note. It carries no city snapshot; the model builds the snapshot itself from read tools (demand, notifications, city_services, budget) after every advance.
_Avoid_: forced pause as the product runtime, polling, a nested overview/problems digest on the advance result, waitedMs, SimWait internals

**Context budget**:
The model conversation's token capacity, using the model's declared window or a smaller budget chosen by the player.
_Avoid_: guessing the window from an endpoint, provider, or model name

**Compaction**:
Reducing older conversation detail to keep current city work within the context budget.
_Avoid_: deleting the session, starting a new chat

**Owned conversation**:
A conversation the external mayor opened for one task. The final text comes back on this chat. The player cannot address it.
_Avoid_: a second chat, the player sending a message to that conversation, a conversation this client does not own, a follow-up, reading or cancelling it as its own tool

**Session record**:
The directory one chat session leaves behind as evidence: its facts, ordered activity, model and city-tool results, and returned files. Additional evidence depends on what that mayor can expose. A record without an end was cut short. What it cannot show is named as a known gap, never filled in.
_Avoid_: agent log, timeline file (the timeline is one part), telemetry, a set of files gathered by hand for acceptance

**Write evidence**:
The city ledger read before and after a write: treasury, development points, building, network edge, and transit line counts, frame, and pause. It lives in the session record. The model never reads it. A write is judged confirmed, diverged, or undetermined from it.
_Avoid_: a snapshot on the write result, a retry trigger, proof while the simulation runs

**Recorded turn**:
One recorded period of mayor work, from accepting queued player input until it finishes, fails, or is stopped. More player messages may arrive during the same turn; background work remains linked to its originating turn.
_Avoid_: one player message, one model request, the complete session

**City observation**:
A city fact read at a particular game time, kept with its source. An earlier reading stays dated until the city is read again. Native history samples describe their own earlier times, while the session acquires that history when the read returns.
_Avoid_: continuously sampled city state, a change automatically attributed to the preceding city action

**Plan**:
The mayor's list of city steps and their completion. The player sees the current list beside the chat; a player message can constrain it without clearing it.
_Avoid_: a statutory plan, `goal` and `success` as the plan, compact JSON as the live plan, gating the tool catalog, the plan prompting a time advance, a live note as the plan, several plans at once

**Background task**:
City work the built-in mayor delegates while it continues the root conversation. The mayor retrieves the outcome when needed. Stop leaves that work running; leaving the city closes it. The player addresses the root conversation.
_Avoid_: a second player chat, an automatic report that wakes the root conversation

### Construction

**Prefab**:
An exact named game asset used by a road, building or other city object.
_Avoid_: a building use or a road class as an exact asset identity

**Construction catalog**:
The game's inventory of assets the player can select for construction, with each asset's name, dimensions, use and milestone availability. A city can offer an asset before its first instance has been built.
_Avoid_: the set of places already built in a city

**Local OSM map**:
The loaded city's editable OpenStreetMap file, in its local coordinate system. Ways describe streets, paths, tracks, utility lines and building lots. Relations describe administrative boundaries and passenger services. Point objects have their own nodes.
_Avoid_: a public OpenStreetMap edit, a rendered city map, a saved game

**Cities: Skylines II OSM Profile**:
The mayor's instructions for describing city places and edits in the local OSM map. They use established OSM conventions for map features and a few tags for game-specific choices.
_Avoid_: a published map standard, a separate file format

**City map snapshot**:
A read-only view of the loaded city for drawing a map in city coordinates. It represents what appeared at the time and place of the read.
_Avoid_: the local OSM map, a city save

**Terrain grading**:
An earthwork operation that changes the city's ground elevations inside a drawn area.
_Avoid_: moving a road to a different height, drawing an observed shoreline

**Ground**:
The road level that follows the terrain.
_Avoid_: an implied bridge at every crossing

**Grade-separated**:
A crossing where the roads pass at different heights.
_Avoid_: a shared junction at the point where their centerlines cross on the map

**Native validation**:
The game's ordinary placement and apply checks. The product does not bypass them.
_Avoid_: Anarchy, `force`, collision bypass

**Network**:
Streets, paths, tracks, pipes, and cables as linear infrastructure.
_Avoid_: "road" as a synonym for every utility line

**Typed network**:
A top-level linear edge classified as road, fresh water, sewage, or low-voltage from native prefab layers. Network inventory, demolition and topology checks share that identity.
_Avoid_: a second utility-versus-road taxonomy; high-voltage as part of this set

**Isolated component**:
A connected set of typed-network edges that does not reach an outside connection (roads) or a road edge (pipes and cables).
_Avoid_: treating every degree-1 dead end as isolated

**Road facts**:
Native road identity in the construction catalog and on a built street: UI-group category, speed limit, car-lane count, highway-rules flag, zoning flag.
_Avoid_: width as the highway test; a new traffic tool

**Administrative district**:
A named game area drawn to manage part of the city.
_Avoid_: an OSM read rectangle, an operational area

**Operational area**:
An owner-linked lot polygon on a facility (storage or extractor). The current product expands only.
_Avoid_: district, a standalone area with no owner

**Specialized-industry hub**:
An independently placeable building prefab that declares an extractor Operational area.
_Avoid_: extractor facility, decorative or animated equipment inside an extraction site

**Roadside object**:
A small object that sits on the side of a road or track, such as a stop, mailbox, or bicycle rack.
_Avoid_: a road feature, a station building, a station sub-stop

**Transit stop**:
A passenger or cargo boarding object. A roadside stop is a roadside object; a station sub-stop comes with the station building. Line tools connect stops that already exist.
_Avoid_: treating the station building as the stop

**Transit line**:
An ordered loop of transit stops applied through the native route tool. Vehicles stay native.
_Avoid_: Gameface `transportLines$` as the write path; a vehicle or production tool

### Perception and authority

**Pointed place**:
A building, road, pipe, cable, or ground point the player marked from the city view, kept as a card on that message. A ground point's coordinates still frame the camera later; a building or road does while it stands, and the next click says it cannot be found once it is gone.
_Avoid_: a pin drawn on the map, a prop, a tool the Agent calls, a district, a Move It selection that relocates the object

**Clip**:
A place in a message that moves the camera on click. The player sends clips as cards on the message. The mayor names them inline.
_Avoid_: an attachment row, a second copy of the place list, a persistent highlight

**Player permission**:
A durable setting that shows or hides one group of city tools. The groups are peers: construction, demolition, treasury and policy, development points, the clock, visual tools, saving, diagnostics, and panel control. A hidden tool is not offered.
_Avoid_: per-call `force`, a confirmation modal after the setting is already on, a read-only/mayor preset, one checkbox per tool

**Diagnostic tools**:
The default-off zone-block readout. Not a permission bypass.
_Avoid_: development tools, development / acceptance tools, anarchy mode

**Panel control**:
A default-off permission to press on-screen panels. It is not limited by the other permissions, and it does not draw on the city.
_Avoid_: a system shell, one tool per panel, world drag gestures
