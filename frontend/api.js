async function request(path, method = "GET", body, token) {
  const headers = {};
  if (token) headers.Authorization = `Bearer ${token}`;
  if (body) headers["Content-Type"] = "application/json";
  const response = await fetch(`/api${path}`, {
    method,
    headers,
    body: body && JSON.stringify(body),
    cache: "no-store",
  });
  if (!response.ok) {
    const error = new Error(`${method} ${path}: HTTP ${response.status}`);
    error.status = response.status;
    throw error;
  }
  if (response.status !== 204 && response.headers.get("content-type")?.includes("application/json")) {
    return response.json();
  }
}

export const getBoard = (id, token) => request(`/kanbans/${id}`, "GET", undefined, token);
export async function getAccessibleBoard(id, token) {
  const board = await getBoard(id, token);
  try {
    const project = await request(`/projects/${board.projectId}`, "GET", undefined, token);
    return { board, teamId: project.teamId };
  } catch (error) {
    if (error.status === 403 || error.status === 404) return null;
    throw error;
  }
}
export const moveTask = (id, position, token) => request(`/tasks/${id}`, "PATCH", position, token);
export const createTask = (boardId, name, columnId, token) =>
  request(`/kanbans/${boardId}/tasks`, "POST", { name, priority: 0, columnId }, token);

export async function openDemoSession(slot, createNew = false) {
  const path = createNew ? "project" : "session";
  const response = await fetch(`/demo/${path}?slot=${slot}`, {
    method: "POST",
    headers: { "X-Kaban-Demo": "1" },
  });
  if (!response.ok) throw new Error(`Не удалось подключить общий тестовый стенд (HTTP ${response.status}).`);
  return response.json();
}

export async function refreshDemoSession(session) {
  const tokens = await request("/auth/tokens/refresh", "POST", undefined, session.refreshToken);
  session.token = tokens.accessToken;
  session.refreshToken = tokens.refreshToken;
}
