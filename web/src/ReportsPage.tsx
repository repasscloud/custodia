import { useState } from 'react';
import { api, file, type Report, type ReportData } from './api';
import { Link, messageOf, useLoad, type Go } from './App';
import { save } from './AssetPage';
import { showDate } from './AssetsPage';

const shown = 1000;

export function ReportsPage({ slug, go }: { slug?: string; go: Go }) {
  const { data, error } = useLoad('reports', () => api<Report[]>('/api/reports'));
  if (error) return <p role="alert" className="bad">{error}</p>;
  if (!data) return <p>Loading…</p>;
  const report = data.find((r) => r.slug === slug);
  if (report) return <Run key={report.slug} report={report} go={go} />;
  return (
    <>
      <h1>Reports</h1>
      {slug && <p className="bad">That report is not available.</p>}
      {data.length === 0 && <p>No reports are turned on. An administrator can turn them on in the desktop app.</p>}
      <ul className="list">{data.map((r) => <li key={r.slug}><Link to={`/reports/${r.slug}`} go={go}>{r.name}</Link><br /><span className="quiet">{r.description}</span></li>)}</ul>
    </>
  );
}

function Run({ report, go }: { report: Report; go: Go }) {
  const [values, setValues] = useState<Record<string, string | null>>(() => Object.fromEntries(report.parameters.map((p) => [p.name, p.default ?? null])));
  const [data, setData] = useState<ReportData>();
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const path = `/api/reports/${report.slug}/run`;
  async function attempt(work: () => Promise<void>) {
    setBusy(true);
    setError('');
    try { await work(); } catch (e) { setError(messageOf(e)); }
    setBusy(false);
  }
  const body = (format: string) => ({ method: 'POST', body: { format, parameters: values } });
  return (
    <>
      <p><Link to="/reports" go={go}>All reports</Link></p>
      <h1>{report.name}</h1>
      <p className="quiet">{report.description}</p>
      <form className="filters" onSubmit={(e) => { e.preventDefault(); void attempt(async () => setData(await api<ReportData>(path, body('json')))); }}>
        {report.parameters.map((p) => (
          <label key={p.name}>{p.label}<input type={p.type} step="any" value={values[p.name] ?? ''} required={p.required} onChange={(e) => setValues({ ...values, [p.name]: e.target.value || null })} /></label>
        ))}
        <button className="main" disabled={busy}>Run report</button>
        {(['xlsx', 'csv', 'pdf'] as const).map((format) => (
          <button key={format} type="button" disabled={busy} onClick={() => void attempt(async () => save(await file(path, body(format)), `${report.slug}.${format}`))}>
            Save {{ xlsx: 'Excel', csv: 'CSV', pdf: 'PDF' }[format]}
          </button>
        ))}
      </form>
      {error && <p role="alert" className="bad">{error}</p>}
      {data && (
        <>
          <p className="quiet">{data.rows.length} rows{data.rows.length > shown ? `. The first ${shown} are shown; save the file for all of them.` : ''}{data.truncated ? ' The report was cut short; narrow it to see everything.' : ''}</p>
          <div className="scroll"><table>
            <thead><tr>{data.columns.map((c, i) => <th key={i}>{c.label}</th>)}</tr></thead>
            <tbody>{data.rows.slice(0, shown).map((r, i) => <tr key={i}>{r.map((v, n) => <td key={n}>{data.columns[n]?.type.toLowerCase() === 'date' ? showDate(v) : v}</td>)}</tr>)}</tbody>
          </table></div>
        </>
      )}
    </>
  );
}
