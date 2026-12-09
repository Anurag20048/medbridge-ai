export async function api<T>(path: string, body?: unknown): Promise<T> {
  const response = await fetch('/api/v1' + path, body === undefined ? undefined : {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-MedBridge': '1' },
    body: JSON.stringify(body),
  })
  if (!response.ok) {
    const payload = await response.json().catch(() => ({}))
    const messages: Record<number, string> = { 401: 'Sign in with a valid account.', 403: 'Access denied.', 404: 'This record is unavailable.', 409: 'The record already exists or its state has changed.', 429: 'Too many attempts. Try again shortly.' }
    throw new Error(payload.detail ?? payload.error ?? messages[response.status] ?? `Request failed (${response.status}).`)
  }
  return response.status === 204 || response.headers.get('content-length') === '0'
    ? undefined as T : response.json()
}
