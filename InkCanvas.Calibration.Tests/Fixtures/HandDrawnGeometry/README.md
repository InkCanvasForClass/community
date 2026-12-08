# Real hand-drawn solid-geometry evaluation corpus

This directory is reserved for **consented, real user sketches**. Synthetic fixtures in
`InkCanvas.Calibration.Tests` are regression tests only and must not be reported as
real-world recognition accuracy.

## Capture protocol

- Ask the contributor to draw one target solid naturally, without snapping or beautification.
- Keep the original WPF stylus points and stroke boundaries; do not smooth, resample, or
  interpolate the submitted sample.
- Record the intended class: `cuboid`, `square_pyramid`, `triangular_prism`,
  `tetrahedron`, or `none` (negative / unrelated sketch).
- Include natural variation: perspective, rounded corners, retracing, pen lifts,
  extra construction lines, crossings, partial sketches, and unrelated nearby strokes.
- Remove names, account identifiers, timestamps, and unrelated personal content.
- Obtain explicit permission before adding any sample to this repository.
- Keep contributors' samples separated between calibration and held-out evaluation sets.
  Never tune thresholds against the held-out set.

## Evaluation

For each held-out sample, store the predicted class, confidence, whether a correction
was applied, and latency. Report per-class recall, precision, false-positive rate on
`none` samples, rejection rate, and p50/p95 latency. Also report the sample count and
confidence interval; do not publish an accuracy percentage when the sample count is too
small to be meaningful.

## Manifest

Use `manifest.csv` for sample metadata. Store anonymized stroke data separately and
reference it by a stable, non-identifying sample ID. Do not commit raw samples until
permission and anonymization have been checked.
