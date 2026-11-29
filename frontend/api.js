async function request(path, method = "GET", body, token) {
  const headers = {};
  if (token) headers.Authorization = `Bearer ${token}`;
  if (body !== undefined) headers["Content-Type"] = "application/json";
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
      if (problem?.detail) detail = problem.detail;
      else if (problem?.title) detail = problem.title;
    }
    const error = new Error(`${method} ${path}: ${detail}`);
    error.status = response.status;
    throw error;
  }
  if (response.status !== 204 && response.headers.get("content-type")?.includes("application/json")) {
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
export const searchUsers = (query, token) =>
  request(`/users?query=${encodeURIComponent(query)}&limit=5`, "GET", undefined, token);

export const listTeams = (token) => request("/teams", "GET", undefined, token);
export const createTeam = (name, token) => request("/teams", "POST", { name }, token);
export const addTeamMember = (teamId, userId, token) =>
  request(`/teams/${teamId}/members`, "POST", { userId }, token);

export const listProjects = (teamId, token) =>
  request(`/teams/${teamId}/projects`, "GET", undefined, token);
export const createProject = (teamId, name, token) =>
  request(`/teams/${teamId}/projects`, "POST", { name }, token);
export const getProject = (id, token) => request(`/projects/${id}`, "GET", undefined, token);

export const listBoards = (projectId, token) =>
  request(`/projects/${projectId}/kanbans`, "GET", undefined, token);
export const createBoard = (projectId, name, token) =>
  request(`/projects/${projectId}/kanbans`, "POST", { name }, token);
export const addColumn = (boardId, name, token) =>
  request(`/kanbans/${boardId}/columns`, "POST", { name }, token);

export const getBoard = (id, token) => request(`/kanbans/${id}`, "GET", undefined, token);

export async function getAccessibleBoard(id, token) {
  try {
    const board = await getBoard(id, token);
    const project = await getProject(board.projectId, token);
    return { board, teamId: project.teamId };
  } catch (error) {
    if (error.status === 403 || error.status === 404) return null;
    throw error;
  }
}

export const moveTask = (id, position, token) =>
  request(`/tasks/${id}`, "PATCH", position, token);

export const createTask = (boardId, name, columnId, token) =>
  request(`/kanbans/${boardId}/tasks`, "POST", { name, priority: 0, columnId }, token);
