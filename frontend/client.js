function createRequestId() {
  const value = new Uint32Array(1);
  crypto.getRandomValues(value);
  return (value[0] & 0x7fffffff) || 1;
}

async function request(path, method = "GET", body, token, requestId) {
  const headers = {};
  if (token) headers.Authorization = `Bearer ${token}`;
  if (body !== undefined) headers["Content-Type"] = "application/json";
  if (requestId !== undefined) headers["Idempotency-Key"] = String(requestId);
  const response = await fetch(`/api${path}`, {
    method,
    headers,
    body: body !== undefined ? JSON.stringify(body) : undefined,
    cache: "no-store",
  });
  if (!response.ok) {
    let detail = `HTTP ${response.status}`;
    if (response.headers.get("content-type")?.includes("json")) {
      const problem = await response.json().catch(() => null);
      const validationErrors = problem?.errors
        ? Object.values(problem.errors).flat().filter(Boolean).join("; ")
        : "";
      if (problem?.detail) detail = problem.detail;
      else if (validationErrors) detail = validationErrors;
      else if (problem?.title) detail = problem.title;
    }
    const error = new Error(`${method} ${path}: ${detail}`);
    error.status = response.status;
    error.requestId = requestId;
    throw error;
  }
  if (response.status !== 204 && response.headers.get("content-type")?.includes("json")) {
    return response.json();
  }
}

export const registerUser = (email, name, password) =>
  request("/users", "POST", { email, name, password });

export const loginUser = (email, password) =>
  request("/auth/sessions", "POST", { email, password });

export const refreshTokens = (refreshToken) =>
  request("/auth/tokens/refresh", "POST", undefined, refreshToken);

export const getMe = (token) => request("/users/me", "GET", undefined, token);
export const searchUsers = (query, limit, token) =>
  request(`/users?query=${encodeURIComponent(query)}&limit=${encodeURIComponent(limit)}`, "GET", undefined, token);

export const listTeams = (token) => request("/teams", "GET", undefined, token);
export const createTeam = (name, token) => request("/teams", "POST", { name }, token);
export const getTeam = (teamId, token) => request(`/teams/${teamId}`, "GET", undefined, token);
export const deleteTeam = (teamId, token) => request(`/teams/${teamId}`, "DELETE", undefined, token);
export const addTeamMember = (teamId, userId, token) =>
  request(`/teams/${teamId}/members`, "POST", { userId }, token);
export const removeTeamMember = (teamId, userId, token) =>
  request(`/teams/${teamId}/members/${userId}`, "DELETE", undefined, token);
export const createTeamRole = (teamId, role, token) =>
  request(`/teams/${teamId}/roles`, "POST", { role }, token);
export const changeMemberRole = (teamId, userId, role, token) =>
  request(`/teams/${teamId}/members/${userId}/roles`, "PATCH", { role }, token);

export const listProjects = (teamId, token) =>
  request(`/teams/${teamId}/projects`, "GET", undefined, token);
export const createProject = (teamId, name, token) =>
  request(`/teams/${teamId}/projects`, "POST", { name }, token);
export const getProject = (id, token) => request(`/projects/${id}`, "GET", undefined, token);
export const deleteProject = (id, token) => request(`/projects/${id}`, "DELETE", undefined, token);

export const listBoards = (projectId, token) =>
  request(`/projects/${projectId}/kanbans`, "GET", undefined, token);
export const createBoard = (projectId, name, token) =>
  request(`/projects/${projectId}/kanbans`, "POST", { name }, token);
export const getBoard = (id, token) => request(`/kanbans/${id}`, "GET", undefined, token);
export const renameBoard = (id, name, token) =>
  request(`/kanbans/${id}`, "PUT", { name }, token);
export const deleteBoard = (id, token) => request(`/kanbans/${id}`, "DELETE", undefined, token);

export const addColumn = (boardId, name, token) =>
  request(`/kanbans/${boardId}/columns`, "POST", { name }, token);
export const renameColumn = (columnId, name, token) =>
  request(`/columns/${columnId}`, "PUT", { name }, token);
export const deleteColumn = (columnId, token) =>
  request(`/columns/${columnId}`, "DELETE", undefined, token);

export const createTask = (boardId, payload, token, requestId = createRequestId()) =>
  request(`/kanbans/${boardId}/tasks`, "POST", {
    name: payload.name,
    description: payload.description ?? null,
    priority: Number(payload.priority ?? 0),
    deadline: payload.deadline ?? null,
    userId: payload.userId ?? null,
    columnId: Number(payload.columnId),
    tagIds: payload.tagIds ?? null,
  }, token, requestId);

export const updateTask = (taskId, payload, token, requestId = createRequestId()) =>
  request(`/tasks/${taskId}`, "PUT", {
    name: payload.name,
    description: payload.description ?? null,
    priority: Number(payload.priority ?? 0),
    deadline: payload.deadline ?? null,
    userId: payload.userId ?? null,
    columnId: Number(payload.columnId),
    tagIds: payload.tagIds ?? null,
  }, token, requestId);

export const moveTask = (id, position, token, requestId = createRequestId()) =>
  request(`/tasks/${id}`, "PATCH", position, token, requestId);

export const deleteTask = (id, token, requestId = createRequestId()) =>
  request(`/tasks/${id}`, "DELETE", undefined, token, requestId);

export async function getAccessibleBoard(id, token) {
  try {
    const board = await getBoard(id, token);
    const project = await getProject(board.projectId, token);
    return { board, project, teamId: project.teamId };
  } catch (error) {
    if (error.status === 403 || error.status === 404 || error.status === 502) return null;
    throw error;
  }
}
