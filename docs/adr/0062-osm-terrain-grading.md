# Level terrain with an OSM edit

Use one new closed OSM way with `area=yes`, `airimayor:terrain=level`, and `airimayor:target_height` in city meters. The way draws the proposed grading area. Game elevations, water observations and the map's recorded heightfield describe the result of city simulation.

Save the grading way in `city.osm`. The game previews the native brush footprint and current elevations, then checks the construction permission, saved proposal and affected ground again before the first stroke.

Use a polygon mask with an inward transition in the native Level brush. Check the brush footprint against the game's unowned map tiles before creating the preview, and run native terrain validation before applying a stroke. Read actual elevations after applying the brush and report measured error from the requested height. Report partial progress explicitly if the ground has already changed when the job stops.

Save terrain grading separately. Road and building placement samples the current ground. Wait for the grading receipt before placing assets on the graded ground.
