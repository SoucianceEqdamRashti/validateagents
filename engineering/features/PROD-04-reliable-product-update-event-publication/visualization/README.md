# PROD-04 outbox model visualization

Open [the offline report](review.html) in a browser. It includes the annotated statechart, the complete grouped pilot chart, concrete walkthroughs, and an explorer for all 300 pilot states.

The pilot narrows the checked-in model to one request and one version and keeps both workers. The saved configuration is unchanged. The full model uses two requests, two versions, and two workers. See the [literate specification](../models/product-update-outbox/specification.md) and [feature review](../pr-review.md#formal-verification-and-model-based-test-design) for bounds, properties, and acceptance evidence. The report illustrates the model's behavior within those bounds.

## Rebuild

Use the shared `pstack-statechart` skill from upstream revision `ab87fbc2134ca71833bfb23e44ac4cb398960053`, TLC 2.19, and Pele 1.9.0. The report uses Python 3.12 and browser JavaScript with no runtime package dependencies.

1. Copy the model and configuration from `../models/product-update-outbox/generated/` into two separate ignored scratch directories. In the pilot copy, set `Requests == 1..1` and `Versions == 1..1`. Keep both workers and the original configuration. Use the other copy as-is for the full run.
2. In each scratch directory, export the DOT graph. Name the outputs `pilot.dot` and `full.dot`, and capture the full run's console output as `full-tlc.log`.

   ```powershell
   java -XX:+UseParallelGC -cp <tla2tools.jar> tlc2.TLC -workers 1 -dump dot,actionlabels model.dot -config ProductUpdateOutbox.cfg ProductUpdateOutbox.tla
   ```

3. Use the checked-in [grouped chart](chart.mmd), or regenerate it with pstack on the pilot copy using [the outbox view](outbox-view.mjs). If you update that projection, check that each edge in the [annotated overview](overview.mmd) still matches its source and destination.
4. Run these commands from this directory. The SVGs go alongside `pilot.dot`. The builder writes `review.html` here and also accepts a gzip-compressed full DOT file.

   ```powershell
   node render-diagrams.mjs <path-to-pele/dist/pele.js> <pilot-output-directory>
   python -B build-report.py <pilot.dot> <full.dot-or-full.dot.gz> <full-tlc.log>
   ```

The original run's raw outputs, where retained locally, are under `TestResults/pstack-pilot/prod04/` at the repository root.
