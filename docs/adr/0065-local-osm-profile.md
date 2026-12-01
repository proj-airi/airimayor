# Use established OSM semantics in the city file

The Local OSM profile is part of the mayor's working instructions. The mayor describes desired places with established OSM tags and geometry, including road lighting, roadside features, lot entrances and station stop areas. Reserve game-specific tags for choices such as a named asset, an exact cubic or a zoning and grading operation.

Publish each city load in a fresh working directory. The game keeps its authoritative baseline for construction and projects it to the file the mayor reads. The saved file retains OSM references, while the native baseline supplies object identity and geometry needed for unchanged objects and conflict checks. Validate affected edits in the game and project the built result back to the same file. Facility tools use the building way ID for the same place reference as the map.
