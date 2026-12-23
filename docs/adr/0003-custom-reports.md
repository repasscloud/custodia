# ADR 0003: Customer-authored reports

Status: accepted, 2026-12-23.

- A report is a folder: a YAML definition (dataset, columns, filters, parameters) and an optional Liquid template.
- **No raw SQL (owner).** It could bypass permissions and would differ per database. Definitions name approved datasets.
- Reports arrive by admin upload or by being placed in the mounted reports directory. Both are validated and stay disabled until an admin enables them. Changed content must be enabled again.
- Every run applies the viewer's permissions, a row limit and a time limit.
- Output is HTML, CSV and XLSX. PDF uses an optional converter container.
- Built-in reports use the same format.
