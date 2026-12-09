import { useState, type ReactNode } from 'react'
import { createRoot } from 'react-dom/client'
import { BrowserRouter, Link, Navigate, NavLink, Route, Routes } from 'react-router-dom'
import { QueryClient, QueryClientProvider, useQuery, useQueryClient, useMutation } from '@tanstack/react-query'
import { useForm } from 'react-hook-form'
import { z } from 'zod'
import { Activity, ArrowRight, BellDot, ChartNoAxesCombined, Circle, Database, FileCode, GitMerge, Inbox, LogOut, Plus, ShieldCheck, Users, Workflow } from 'lucide-react'
import { Bar, BarChart, CartesianGrid, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { api } from './api'
import './style.css'

const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 1000 } } })
const roles = ['Administrator', 'Engineer', 'Analyst', 'Operations'] as const
type Role = typeof roles[number]
type Session = { name: string; role: Role; organization: string }
type Row = Record<string, unknown>
type Field = { name: string; label: string; options?: { value: string; label: string }[]; type?: string }
const option = (value: string) => ({ value, label: value })
const identifier = z.string().regex(/^[a-zA-Z0-9][a-zA-Z0-9._-]{2,49}$/, 'Enter a 3–50 character identifier.')
const humanize = (value: string) => value.replace(/([a-z])([A-Z])/g, '$1 $2').replace(/^./, letter => letter.toUpperCase())
const dateTime = (value: number) => new Date(value).toLocaleString()
const conditional = (error: unknown) => error instanceof Error ? <p role="alert" className="error">{error.message}</p> : null

function Form({ fields, schema, save, label, onSaved }: { fields: Field[]; schema: z.ZodType<Row>; save: (data: Row) => Promise<unknown>; label: string; onSaved?: (value: unknown) => void }) {
  const form = useForm<Record<string, string>>()
  const [notice, setNotice] = useState('')
  const mutation = useMutation({ mutationFn: save, onSuccess: value => { form.reset(); setNotice('Saved successfully.'); onSaved?.(value) } })
  return <form onSubmit={form.handleSubmit(data => {
    setNotice('')
    mutation.reset()
    const parsed = schema.safeParse(data)
    if (!parsed.success) {
      for (const issue of parsed.error.issues) form.setError(String(issue.path[0]), { message: issue.message })
      return
    }
    mutation.mutate(parsed.data)
  })}>
    {fields.map(field => <label key={field.name}>{field.label}
      {field.options ? <select aria-label={field.label} {...form.register(field.name)}><option value="">Select…</option>{field.options.map(item => <option key={item.value} value={item.value}>{item.label}</option>)}</select>
        : field.type === 'textarea' ? <textarea spellCheck={false} rows={7} {...form.register(field.name)} />
        : <input type={field.type ?? 'text'} autoComplete={field.type === 'password' ? 'current-password' : undefined} {...form.register(field.name)} />}
      {form.formState.errors[field.name]?.message && <small role="alert" className="error">{form.formState.errors[field.name]?.message}</small>}
    </label>)}
    {conditional(mutation.error)}
    {notice && <small role="status">{notice}</small>}
    <button className="primary" disabled={mutation.isPending}>{mutation.isPending ? 'Saving…' : label} <ArrowRight size={15} /></button>
  </form>
}

function Login() {
  return <main className="login"><section className="login-brand"><div className="brand"><span><Activity size={25} /></span> MedBridge AI</div><h1>Healthcare data exchange</h1><p>Review message processing, patient identities, and integration activity in one workspace.</p><div className="login-decoration"><Workflow size={160} strokeWidth={0.6} /></div></section>
    <section className="login-form"><h2>Sign in</h2><p>Enter your MedBridge account details.</p><Form
      fields={[{ name: 'name', label: 'Username' }, { name: 'password', label: 'Password', type: 'password' }]}
      schema={z.object({ name: z.string().trim().min(1).max(50), password: z.string().min(1).max(128) })}
      save={data => api('/auth/login', data)} label="Sign in" onSaved={value => client.setQueryData(['session'], value)} /></section></main>
}

const nav = [
  { to: '/operations', label: 'Operations overview', icon: ChartNoAxesCombined, roles: ['Administrator', 'Operations'] },
  { to: '/messages', label: 'Message inbox', icon: Inbox, roles: ['Administrator', 'Engineer'] },
  { to: '/deadletter', label: 'Dead-letter queue', icon: BellDot, roles: ['Administrator', 'Engineer'] },
  { to: '/sources', label: 'Integration sources', icon: Workflow, roles: ['Administrator', 'Engineer'] },
  { to: '/resources', label: 'FHIR explorer', icon: FileCode, roles: ['Administrator', 'Engineer'] },
  { to: '/identities', label: 'Patient index', icon: Database, roles: ['Administrator', 'Analyst'] },
  { to: '/quality', label: 'Data quality', icon: ShieldCheck, roles: ['Administrator', 'Analyst'] },
  { to: '/reviews', label: 'Identity reviews', icon: GitMerge, roles: ['Administrator', 'Analyst'] },
  { to: '/users', label: 'User management', icon: Users, roles: ['Administrator'] },
  { to: '/audit', label: 'Audit history', icon: ShieldCheck, roles: ['Administrator'] },
]
function App() {
  const session = useQuery({ queryKey: ['session'], queryFn: () => api<Session>('/auth/me') })
  const [dark, setDark] = useState(() => localStorage.getItem('medbridge-theme') === 'dark')
  const [collapsed, setCollapsed] = useState(false)
  const logout = useMutation({ mutationFn: () => api('/auth/logout', {}), onSuccess: () => {
    client.removeQueries({ predicate: query => query.queryKey[0] !== 'session' })
    client.setQueryData(['session'], null)
  } })
  if (session.isPending) return <div className="loading">Checking session…</div>
  if (!session.data) return <Login />
  const user = session.data
  const links = nav.filter(item => item.roles.includes(user.role))
  const screens = [<Operations />, <Messages />, <Messages key="deadletter" dead />, <Sources />, <Resources />, <Identities />, <Quality />, <Reviews />, <UsersPage />, <AuditPage />]
  return <div className={`shell ${dark ? 'dark' : ''} ${collapsed ? 'collapsed' : ''}`}>
    <aside><div className="brand"><span><Activity size={21} /></span><b>MedBridge AI</b></div>
      <nav aria-label="Main navigation">{links.map(({ to, label, icon: Icon }) => <NavLink key={to} to={to} title={label} aria-label={label}><Icon size={18} /><span>{label}</span></NavLink>)}</nav>
      <div className="sidebar-bottom"><Circle size={8} fill="currentColor" /><span> Synthetic workspace</span></div>
    </aside>
    <section className="main"><header><div className="top-left"><button className="text-button" aria-expanded={!collapsed} onClick={() => setCollapsed(!collapsed)}>☰ <span className="sr-only">Toggle navigation</span></button><span>{humanize(user.role)} portal</span></div><div className="account"><button className="text-button" onClick={() => { setDark(!dark); localStorage.setItem('medbridge-theme', !dark ? 'dark' : 'light') }}>{dark ? 'Light' : 'Dark'} mode</button><strong>{user.name}</strong><button className="text-button" onClick={() => logout.mutate()} aria-label="Sign out"><LogOut size={18} /></button></div></header>
      {conditional(logout.error)}
      <main className="content"><Routes>
        {nav.map((item, index) => links.includes(item) && <Route key={item.to} path={item.to} element={screens[index]} />)}
        <Route path="*" element={<Navigate to={links[0].to} replace />} />
      </Routes></main>
    </section>
  </div>
}

function Title({ title, subtitle, children }: { title: string; subtitle: string; children?: ReactNode }) {
  return <div className="title"><div><h1>{title}</h1><p>{subtitle}</p></div>{children}</div>
}
function Panel({ title, children }: { title: string; children: ReactNode }) {
  return <section className="panel"><h2>{title}</h2>{children}</section>
}
function Status({ value }: { value: string }) { return <span className={`pill ${/Dead|Reject|Reversed|Inactive/.test(value) ? 'bad' : /Queued|Pending|Retry/.test(value) ? 'waiting' : ''}`}>{value}</span> }
function Table({ columns, rows, render }: { columns: string[]; rows?: Row[]; render?: (key: string, row: Row) => ReactNode }) {
  if (!rows?.length) return <p className="empty">{rows ? 'No records found.' : 'Loading records…'}</p>
  return <div className="table-wrap"><table><thead><tr>{columns.map(key => <th key={key}>{humanize(key)}</th>)}</tr></thead><tbody>
    {rows.map((row, index) => <tr key={String(row.id ?? index)}>{columns.map(key => <td key={key}>{render?.(key, row) ?? String(row[key] ?? '—')}</td>)}</tr>)}
  </tbody></table></div>
}
function useRows(path: string, refresh?: number) {
  return useQuery({ queryKey: [path], queryFn: () => api<Row[]>(path), refetchInterval: refresh })
}
function Action({ label, path, body = {}, onSaved }: { label: string; path: string; body?: Row; onSaved: () => void }) {
  const mutation = useMutation({ mutationFn: () => api(path, body), onSuccess: onSaved })
  return <span className="action"><button disabled={mutation.isPending} onClick={() => { if (window.confirm(`${label} this record?`)) mutation.mutate() }}>{mutation.isPending ? 'Working…' : label}</button>{conditional(mutation.error)}</span>
}

function Sources() {
  const sources = useRows('/integrations')
  return <><Title title="Integration sources" subtitle="Register the synthetic systems that submit messages." /><div className="split"><Panel title="Registered sources">{conditional(sources.error)}<Table rows={sources.data} columns={['name', 'kind', 'id']} /></Panel>
    <Panel title="Register a source"><Form fields={[{ name: 'name', label: 'Source identifier' }, { name: 'kind', label: 'System type', options: ['EHR', 'Laboratory', 'Billing', 'Appointment'].map(option) }]}
      schema={z.object({ name: identifier, kind: z.enum(['EHR', 'Laboratory', 'Billing', 'Appointment']) })} save={data => api('/integrations', data)} label="Register source" onSaved={() => sources.refetch()} /></Panel></div></>
}

function Messages({ dead = false }: { dead?: boolean }) {
  const [search, setSearch] = useState('')
  const [page, setPage] = useState(0)
  const [selected, select] = useState('')
  const [compose, setCompose] = useState(false)
  const sources = useRows('/integrations')
  const path = '/messages?' + new URLSearchParams({ search, page: String(page), ...(dead && { state: 'Dead-lettered' }) })
  const messages = useQuery({ queryKey: [path], queryFn: () => api<{ total: number; rows: Row[] }>(path), refetchInterval: 3000 })
  const detail = useQuery({ queryKey: ['message', selected], queryFn: () => api<{ message: Row; attempts: Row[]; delivery?: {state: string; tries: number; error: string} }>('/messages/' + selected), enabled: Boolean(selected) })
  return <><Title title={dead ? 'Dead-letter queue' : 'Message inbox'} subtitle={dead ? 'Investigate failures and replay eligible messages.' : 'Submit and trace incoming HL7 messages.'}>
    {!dead && <button className="primary" onClick={() => setCompose(!compose)}><Plus size={17} />{compose ? 'Close composer' : 'Submit HL7'}</button>}</Title>
    {compose && <Panel title="Submit an HL7 message"><Form fields={[{ name: 'source', label: 'Source', options: (sources.data ?? []).map(row => ({ value: String(row.id), label: String(row.name) })) }, { name: 'raw', label: 'HL7 payload', type: 'textarea' }]}
      schema={z.object({ source: z.string().min(1), raw: z.string().min(1).max(64000) })} save={data => api('/hl7', data)} label="Send message" onSaved={value => { select(String((value as Row).id)); messages.refetch() }} />
      {!sources.data?.length && <Link to="/sources">Register a source</Link>}</Panel>}
    <Panel title="Message history"><div className="filter"><label>Search by control ID or type<input value={search} onChange={event => { setSearch(event.target.value); setPage(0) }} /></label></div>
      {conditional(messages.error)}<Table columns={['control', 'type', 'state', 'tries', 'received', 'details']} rows={messages.data?.rows} render={(key, row) =>
        key === 'state' ? <Status value={String(row.state)} /> : key === 'received' ? dateTime(Number(row.received)) :
          key === 'details' ? <button onClick={() => { select(String(row.id)); if (selected === row.id) detail.refetch() }}>Inspect</button> : undefined} />
      <div className="pagination"><button onClick={() => setPage(page - 1)} disabled={page === 0}>Previous</button><span>Page {page + 1} · {messages.data?.total ?? 0} records</span><button onClick={() => setPage(page + 1)} disabled={(page + 1) * 30 >= (messages.data?.total ?? 0)}>Next</button></div></Panel>
    {selected && <Panel title="Message detail">{conditional(detail.error)}
      {detail.data && <><Status value={String(detail.data.message.state)} /><p>{String(detail.data.message.error ?? '')}</p>
        <pre>{String(detail.data.message.raw).replaceAll('\r', '\n')}</pre>
        {detail.data.delivery && <p>Delivery: <Status value={detail.data.delivery.state} /> · {detail.data.delivery.tries} attempts. {detail.data.delivery.error}</p>}
        {detail.data.delivery?.state === 'Failed' && <Action label="Retry delivery" path={`/messages/${selected}/retry-delivery`} onSaved={() => detail.refetch()} />}
        <Table columns={['state', 'at', 'error']} rows={detail.data.attempts} render={(key, row) => key === 'at' ? dateTime(Number(row.at)) : undefined} />
        {['Transformed', 'Dead-lettered'].includes(String(detail.data.message.state)) && detail.data.message.type !== 'Invalid' &&
          <Action label="Replay" path={`/messages/${selected}/replay`} onSaved={() => { messages.refetch(); detail.refetch() }} />}
      </>}</Panel>}</>
}

function Resources() {
  const [type, setType] = useState('')
  const [selected, select] = useState('')
  const result = useRows('/fhir' + (type ? '?type=' + type : ''))
  const detail = useQuery({ queryKey: ['resource', selected], queryFn: () => api<Row>('/fhir/' + selected), enabled: Boolean(selected) })
  return <><Title title="FHIR explorer" subtitle="Explore resources generated from accepted HL7 messages." /><Panel title="Resources">
    <label>Resource type<select value={type} onChange={event => { setType(event.target.value); select('') }}><option value="">All types</option>{['Patient', 'Encounter', 'ServiceRequest', 'Observation', 'DiagnosticReport', 'Appointment', 'Condition', 'AllergyIntolerance'].map(value => <option key={value}>{value}</option>)}</select></label>
    {conditional(result.error)}<Table rows={result.data} columns={['type', 'id', 'details']} render={(key, row) => key === 'details' ? <button onClick={() => select(`${row.type}/${row.id}`)}>Inspect JSON</button> : undefined} /></Panel>
    {selected && <Panel title="Resource JSON">{conditional(detail.error)}{detail.data && <pre>{JSON.stringify(detail.data, null, 2)}</pre>}</Panel>}</>
}

function Identities() {
  const [search, setSearch] = useState('')
  const rows = useRows('/mpi?search=' + encodeURIComponent(search))
  return <><Title title="Patient index" subtitle="Search synthetic patient records and their source identifiers." /><Panel title="Source identities">
    <label>Search patients<input value={search} onChange={event => setSearch(event.target.value)} placeholder="Name or external ID" /></label>
    {conditional(rows.error)}<Table columns={['given', 'family', 'birth', 'external', 'linkedTo']} rows={rows.data} /></Panel></>
}

function Quality() {
  const result = useQuery({ queryKey: ['quality'], queryFn: () => api<{ records: number; evaluated: number; missing: number; completeness: number | null; issues: Row[] }>('/quality/patients') })
  const data = result.data
  return <><Title title="Data quality" subtitle="Check patient records for missing names and birth dates." />
    <div className="stats">{[['Patient records', data?.records], ['Fields checked', data?.evaluated], ['Missing fields', data?.missing], ['Completeness', data?.completeness == null ? null : `${(data.completeness * 100).toFixed(1)}%`]].map(([label, value]) => <div className="metric" key={label}><span>{label}</span><strong>{value ?? '—'}</strong></div>)}</div>
    <Panel title="Missing demographic fields">{conditional(result.error)}<Table columns={['external', 'field']} rows={data?.issues.map((row, index) => ({ ...row, id: `${row.id}-${index}` }))} /></Panel></>
}

function Reviews() {
  const reviews = useRows('/reconciliation', 4000)
  return <><Title title="Identity reviews" subtitle="Compare evidence and approve, reject, or reverse patient identity links." />{conditional(reviews.error)}
    {!reviews.data?.length && <Panel title="Review queue"><p className="empty">{reviews.isPending ? 'Loading reviews…' : 'No candidates to review.'}</p></Panel>}
    {reviews.data?.map(row => {
      const left = row.left as Row, right = row.right as Row
      const choices = row.state === 'Pending' ? ['approve', 'reject'] : row.state === 'Approved' ? ['unmerge'] : []
      return <Panel key={String(row.id)} title={`Candidate · ${(Number(row.score) * 100).toFixed(1)}% model score`}>
        <Status value={String(row.state)} /><Table columns={['given', 'family', 'birth', 'external', 'source']} rows={[left, right]} />
        <details><summary>Matching evidence</summary><pre>{JSON.stringify(JSON.parse(String(row.evidence)), null, 2)}</pre></details>
        <div className="actions">{choices.map(decision => <Action key={decision} label={humanize(decision)} path={`/reconciliation/${row.id}/${decision}`} onSaved={() => reviews.refetch()} />)}</div>
      </Panel>
    })}</>
}

function UsersPage() {
  const users = useRows('/users')
  const self = client.getQueryData<Session>(['session'])
  return <><Title title="User management" subtitle="Create accounts and manage access for this workspace." /><div className="split"><Panel title="Accounts">{conditional(users.error)}
    <Table rows={users.data} columns={['name', 'role', 'status', 'action']} render={(key, row) =>
      key === 'status' ? <Status value={row.active ? 'Active' : 'Inactive'} /> : key === 'action' ? row.name === self?.name ? 'Current session' :
        <Action label={row.active ? 'Deactivate' : 'Activate'} path={`/users/${row.id}/active`} body={{ active: !row.active }} onSaved={() => users.refetch()} /> : undefined} /></Panel>
    <Panel title="Create account"><Form fields={[{ name: 'name', label: 'Username' }, { name: 'password', label: 'Password (14+ characters)', type: 'password' }, { name: 'role', label: 'Role', options: roles.map(option) }]}
      schema={z.object({ name: identifier, password: z.string().min(14).max(128), role: z.enum(roles) })}
      save={data => api('/users', data)} label="Create account" onSaved={() => users.refetch()} /></Panel></div></>
}
function AuditPage() {
  const events = useRows('/audit')
  const verify = useMutation({ mutationFn: () => api<{ valid: boolean; events?: number; firstInvalid?: number }>('/audit/integrity') })
  return <><Title title="Audit history" subtitle="Inspect recorded activity and verify the workspace audit chain."><button className="primary" disabled={verify.isPending} onClick={() => verify.mutate()}><ShieldCheck size={17} /> Verify chain</button></Title>
    {conditional(verify.error)}{verify.data && <p role="status">{verify.data.valid ? `Verified ${verify.data.events} events.` : `Integrity check failed at event ${verify.data.firstInvalid}.`}</p>}
    <Panel title="Recent activity">{conditional(events.error)}<Table columns={['at', 'action', 'actor', 'target']} rows={events.data} render={(key, row) => key === 'at' ? dateTime(Number(row.at)) : undefined} /></Panel></>
}
type Report = { deliveries: { state: string; count: number }[]; total: number; transformed: number; failed: number; pending: number; pendingReviews: number; p95: number | null; trend: { day: string; count: number }[] }
function Operations() {
  const [since, setSince] = useState('')
  const [until, setUntil] = useState('')
  const range = new URLSearchParams()
  if (since) range.set('since', String(Date.parse(since)))
  if (until) range.set('until', String(Date.parse(until) + 86400000))
  const report = useQuery({ queryKey: ['report', range.toString()], queryFn: () => api<Report>('/reports/operations?' + range), refetchInterval: 4000 })
  const stats = report.data
  return <><Title title="Operations overview" subtitle="Track message volumes, processing status, and review workload.">
    <a className="primary" href={'/api/v1/reports/operations.csv?' + range}>Export CSV</a></Title>
    <div className="filters"><label>From (UTC)<input type="date" value={since} onChange={event => setSince(event.target.value)} /></label><label>Through (UTC)<input type="date" min={since || undefined} value={until} onChange={event => setUntil(event.target.value)} /></label></div>
    {conditional(report.error)}
    <div className="stats">{([['Received', stats?.total, Inbox], ['Transformed', stats?.transformed, Workflow], ['Pending', stats?.pending, Activity], ['Dead-lettered', stats?.failed, BellDot]] as const).map(([label, value, Icon]) =>
      <div className="metric" key={label}><span><Icon size={18} />{label}</span><strong>{value ?? '—'}</strong></div>)}</div>
    <div className="split"><Panel title="Message volume">{stats?.trend.length ? <div style={{ height: 300 }}><ResponsiveContainer width="100%" height="100%"><BarChart data={stats.trend}><CartesianGrid strokeDasharray="3 3" vertical={false} /><XAxis dataKey="day" /><YAxis allowDecimals={false} /><Tooltip /><Bar isAnimationActive={false} maxBarSize={80} dataKey="count" fill="#07857c" radius={[5, 5, 0, 0]} /></BarChart></ResponsiveContainer></div> : <p className="empty">{report.isPending ? 'Loading activity…' : 'No messages in this date range.'}</p>}</Panel>
    <Panel title="Workflow health"><dl><dt>P95 processing latency</dt><dd>{stats?.p95 == null ? '—' : `${stats.p95} ms`}</dd><dt>Pending identity reviews</dt><dd>{stats?.pendingReviews ?? '—'}</dd><dt>Delivered bundles</dt><dd>{stats?.deliveries.find(item => item.state === 'Delivered')?.count ?? (stats ? 0 : '—')}</dd></dl></Panel></div></>
}

createRoot(document.getElementById('root')!).render(<QueryClientProvider client={client}><BrowserRouter><App /></BrowserRouter></QueryClientProvider>)
