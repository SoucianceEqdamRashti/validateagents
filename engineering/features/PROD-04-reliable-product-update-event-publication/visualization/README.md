# PROD-04 outbox model visualization

Open [the offline report](review.html) in a browser. It includes the annotated statechart, the complete grouped pilot chart, concrete walkthroughs, and an explorer for all 300 pilot states.

The pilot narrows the checked-in model to one request and one version and keeps both workers. The saved configuration is unchanged. The full model uses two requests, two versions, and two workers. See the [literate specification](../models/product-update-outbox/specification.md) and [feature review](../pr-review.md#formal-verification-and-model-based-test-design) for bounds, properties, and acceptance evidence. The report illustrates the model's behavior within those bounds.

## Rebuild

Use the shared `pstack-statechart` skill from upstream revision `ab87fbc2134ca71833bfb23e44ac4cb398960053`, TLC 2.19, and Pele 1.9.0. The report uses Python 3.12 and browser JavaScript with no runtime package dependencies.

1. Copy the model and configuration from `../models/product-update-outbox/generated/` into separate `pilot` and `full` directories under the ignored `artifacts/outbox-visualization/` directory at the repository root. In the pilot copy, set `Requests == 1..1` and `Versions == 1..1`. Keep both workers and the original configuration. Use the other copy as-is for the full run.
2. Set `$tlcJar` to the absolute path of the pinned TLC JAR. Run the first command in the `pilot` directory and the second in `full`.

   ```powershell
   java -XX:+UseParallelGC -cp $tlcJar tlc2.TLC -workers 1 -dump 'dot,actionlabels' pilot.dot -config ProductUpdateOutbox.cfg ProductUpdateOutbox.tla
   java -XX:+UseParallelGC -cp $tlcJar tlc2.TLC -workers 1 -dump 'dot,actionlabels' full.dot -config ProductUpdateOutbox.cfg ProductUpdateOutbox.tla 2>&1 |
       Tee-Object -FilePath full-tlc.log
   ```

3. Use the checked-in [grouped chart](chart.mmd), or regenerate it with pstack on the pilot copy using [the outbox view](outbox-view.mjs). If you update that projection, check that each edge in the [annotated overview](overview.mmd) still matches its source and destination.
4. Set `$peleModule` to the path to Pele's `dist/pele.js`. Run these commands from this directory. The SVGs go alongside `pilot.dot`. The builder writes `review.html` here and also accepts a gzip-compressed full DOT file.

   ```powershell
   $outputs = '../../../../artifacts/outbox-visualization'
   node render-diagrams.mjs $peleModule "$outputs/pilot"
   python -B build-report.py "$outputs/pilot/pilot.dot" "$outputs/full/full.dot" "$outputs/full/full-tlc.log"
   ```
