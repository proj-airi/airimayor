# Message clips are inline

A place the mayor names in its reply is a `<clip>` tag inside the text. It renders as an inline link that moves the camera on click, like the card on a player message. The tag carries the kind and the entity ID or ground coordinates. The tag body supplies the label. For example, `<clip kind="building" index="18432" version="7">the school</clip>` names a building. The mayor can cite IDs from Pointed at lines and tool results. Malformed tags and tags shown in code stay plain text. [Pointed places](./0043-pointed-places.md)

## Considered Options

- **Attachments on agent messages.** Rejected: the reference belongs where it is named. A second card row under every agent message duplicates the place list the player already reads in the text.
- **Persistent highlight on clip click.** Rejected: no exit gesture reads naturally. Clicking only moves the camera; the next click says it cannot be found once the object is gone, same as pointed-place cards.
