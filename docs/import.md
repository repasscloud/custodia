# Bulk import

1. **Upload** a CSV or XLSX file: `POST /api/imports` (form field `file`). Limits: 20 MB, 20,000 rows, 200 columns. The first row must be the header, and only the first sheet is read.
2. **Map** columns. The response suggests a mapping; correct it, and choose **Save this layout** to use it again. Saved layouts are shared by everyone who can import. They remember the options too, but never "leave problem rows out", which you choose for each file.
3. **Preview**: `POST /api/imports/{id}/preview`. Nothing is saved. Returns counts, a sample, records that would be created, and every problem with its spreadsheet row number. `errors.csv` gives the problems as a file.
4. **Commit**: `POST /api/imports/{id}/commit`. All valid rows are saved together or none are. Repeating a commit is safe.
5. **Undo**: `POST /api/imports/{id}/undo` archives the assets the import added, and puts back the earlier values of those it updated. Assets that have changed since are left alone and listed. Add `?check=true` to see the result without changing anything. Categories, places and people that the import added stay. An import can be undone once.

To bring a whole standalone register with its photos, see [moving to a server](standalone.md#moving-to-a-server).

## What is kept
The spreadsheet is deleted from the server when its import finishes. One that was uploaded and never imported is deleted after 7 days, at the next upload. If storage refuses a deletion, the next upload tries again. The list of imports, what each changed, and saved layouts stay.

## Rules
- Rows are matched by asset tag. Mode `Create`, `Update` or `Upsert`.
- A blank cell leaves the existing value alone. It never clears it.
- Rows with problems stop the commit unless you choose to skip them.
- Text dates must match the chosen format (`yyyy-MM-dd`, `dd/MM/yyyy` or `MM/dd/yyyy`). It is never guessed. Real Excel dates always work.
- Write places in a tree as `Adelaide > Head Office > Level 1`. A name on its own works if only one record has it.
- People match by name, email or external ID. Importing people never creates logins or uses seats.
- With "create missing", unknown categories, places, departments, suppliers and people are added. This also needs the structure permission.
- A parent asset must already be in the register: import parents first.
