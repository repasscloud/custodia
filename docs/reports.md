# Writing your own reports

A report is a folder holding `report.yaml` and, if you want your own layout, `template.liquid`. The reports shipped in [`reports/`](../reports) use the same format, so copy one to start.

## Adding a report
- **Upload:** `POST /api/reports` with form fields `slug` (the report ID), `definition` and optionally `template`; or
- **Copy** the folder into the reports directory connected to the API (`/data/reports` in Docker). The folder name is the report ID: lower-case letters, numbers and hyphens.

Either way the report is checked and stays **off** until an administrator enables it. If its files change later, it switches off until someone reviews and enables it again. `GET /api/reports/manage` lists every report and any problems found in it.

## Definition
```yaml
name: Laptops due for replacement
description: Laptops older than the chosen date.
dataset: assets
columns:
  - field: tag
    label: Asset tag
  - field: name
  - field: custom:RAM (GB)      # any custom field, by name
  - field: purchaseDate
parameters:
  - name: olderThan
    label: Bought before
    type: date                  # text, number or date
    default: today-1095
    required: true
filters:
  - field: category
    op: eq
    value: Laptop
  - field: purchaseDate
    op: lt
    parameter: olderThan
groupBy: department
sort:
  - field: purchaseDate
    descending: false
```

- **Datasets:** `assets`, `loans`, `maintenance`, `stocktakes` and `audit`. `GET /api/reports/datasets` lists every field.
- **Operators:** text fields use `eq`, `ne`, `contains`, `in` (with `values: [A, B]`), `empty`, `notEmpty`. Numbers and dates use `eq`, `ne`, `lt`, `lte`, `gt`, `gte`, `empty`, `notEmpty`. Text ignores case. All filters must match.
- **Dates:** `2026-12-31`, `today`, `today+90` or `today-30`. "Today" is the date in your `Organisation__TimeZone` (UTC if not set), and times are shown in that zone too.
- A filter whose optional parameter is left blank is skipped.
- Custom fields can be columns and filters, but not `sort` or `groupBy`.
- There is no SQL. Reports always respect the viewer's permissions and department.

## Template
Templates use [Liquid](https://shopify.github.io/liquid/). Available values:
- `report.name`, `report.description`, `report.organisation`, `report.generatedAt`, `report.count`, `report.truncated`
- `parameters`: each has `label` and `value`
- `columns`: the column labels
- `rows`: each has `cells` (in column order) and every field by name, such as `row.tag` or `row["RAM (GB)"]`
- `groups`: each has `name`, `count` and `rows`

```liquid
<h1>{{ report.organisation }}: {{ report.name }}</h1>
{% for row in rows %}<p><b>{{ row.tag }}</b> {{ row.name }}</p>{% endfor %}
```

Values are escaped automatically. Put CSS in a `<style>` block and embed logos as `data:` images: scripts and outside files are blocked.

## Output and limits
- Formats: `json`, `html`, `csv`, `xlsx`, and `pdf` if a [Gotenberg](https://gotenberg.dev) container is set in `Reports__PdfConverterUrl`. Without it, print the HTML version.
- `Reports__MaxRows` (10,000, at most 50,000) and `Reports__TimeoutSeconds` (30). A cut-off report says so.
