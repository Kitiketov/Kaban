import { randomUUID } from "node:crypto";
import { readFileSync, renameSync, writeFileSync } from "node:fs";
import { createServer } from "node:http";

const columnNames = ["К работе", "В работе", "Готово"];
const demoTasks = [
  ["Описать сценарий переноса", 0],
  ["Проверить порядок карточек", 0],
  ["Открыть доску во второй вкладке", 0],
  ["Перенести карточку между колонками", 1],
  ["Подготовить тестовые данные", 2],
];

async function request(path, method = "GET", body, token) {
  const headers = {};
  if (token) headers.Authorization = `Bearer ${token}`;
  if (body) headers["Content-Type"] = "application/json";
  const response = await fetch(`http://api/api${path}`, {
    method,
    headers,
    body: body && JSON.stringify(body),
    signal: AbortSignal.timeout(40000),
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

const getBoard = (id, token) => request(`/kanbans/${id}`, "GET", undefined, token);

const createTask = (boardId, name, columnId, token) =>
  request(`/kanbans/${boardId}/tasks`, "POST", { name, priority: 0, columnId }, token);

const stateFile = "/data/demo.json";
let queue = Promise.resolve();

function withDemoState(callback) {
  const operation = queue.then(async () => {
    let state = {};
    try {
      state = JSON.parse(readFileSync(stateFile, "utf8"));
    } catch (error) {
      if (error.code !== "ENOENT") throw error;
    }
    const save = () => {
      writeFileSync(`${stateFile}.tmp`, JSON.stringify(state), { mode: 0o600 });
      renameSync(`${stateFile}.tmp`, stateFile);
    };
    return callback(state, save);
  });
  queue = operation.catch(() => {});
  return operation;
}

async function signIn(state, save, slot) {
  const key = slot === "2" ? "secondCredentials" : "credentials";
  if (!state[key]) {
    state[key] = {
      email: `kaban-demo-${randomUUID()}@example.com`,
      password: randomUUID(),
    };
    save();
  }
  const credentials = state[key];
  try {
    return await request("/auth/sessions", "POST", credentials);
  } catch (error) {
    if (error.status !== 401) throw error;
    await request("/users", "POST", { ...credentials, name: `Пользователь ${slot}` });
    return request("/auth/sessions", "POST", credentials);
  }
}

function openDemoSession(slot) {
  return withDemoState(async (state, save) => {
    const owner = await signIn(state, save, "1");
    if (!state.teamId) {
      const team = await request("/teams", "POST", { name: "Тестовая команда" }, owner.accessToken);
      state.teamId = team.id;
      save();
    }
    const session = slot === "2" ? await signIn(state, save, slot) : owner;
    const profile = await request("/users/me", "GET", undefined, session.accessToken);
    if (slot === "2") {
      const team = await request(`/teams/${state.teamId}`, "GET", undefined, owner.accessToken);
      if (!team.members.some((member) => member.userId === profile.id)) {
        await request(`/teams/${state.teamId}/members`, "POST", { userId: profile.id }, owner.accessToken);
      }
    }
    const team = await request(`/teams/${state.teamId}`, "GET", undefined, session.accessToken);
    return { token: session.accessToken, refreshToken: session.refreshToken, userId: profile.id, teamId: team.id, teamName: team.name };
  });
}

function prepareBoard(session, createNew = false) {
  return withDemoState(async (state, save) => {
    const { token, teamId } = session;
    if (!createNew && state.ready) return getBoard(state.boardId, token);

    if (createNew && state.ready) {
      delete state.projectId;
      delete state.boardId;
      state.ready = false;
      save();
    }
    if (!state.projectId) {
      const project = await request(`/teams/${teamId}/projects`, "POST", { name: "Тестовый проект" }, token);
      state.projectId = project.id;
      save();
    }
    if (!state.boardId) {
      const board = await request(`/projects/${state.projectId}/kanbans`, "POST", { name: "Тестовая доска" }, token);
      state.boardId = board.id;
      save();
    }

    const board = await getBoard(state.boardId, token);
    const columns = new Map(board.columns.map((column) => [column.name, column]));
    for (const name of columnNames) {
      if (!columns.has(name)) {
        const column = await request(`/kanbans/${board.id}/columns`, "POST", { name }, token);
        columns.set(name, column);
      }
    }
    const existingNames = new Set(board.columns.flatMap((column) => column.tasks.map((task) => task.name)));
    for (const [name, index] of demoTasks) {
      if (!existingNames.has(name)) {
        await createTask(board.id, name, columns.get(columnNames[index]).id, token);
      }
    }
    const snapshot = await getBoard(board.id, token);
    state.ready = true;
    save();
    return snapshot;
  });
}


createServer(async (req, res) => {
  const url = new URL(req.url, "http://demo");
  const slot = url.searchParams.get("slot");
  const createNew = url.pathname === "/demo/project";
  if (req.method !== "POST" || req.headers["x-kaban-demo"] !== "1" ||
      (!createNew && url.pathname !== "/demo/session") || !["1", "2"].includes(slot)) {
    res.writeHead(404).end();
    return;
  }

  try {
    const session = await openDemoSession(slot);
    const board = await prepareBoard(session, createNew);
    res.writeHead(200, { "Content-Type": "application/json", "Cache-Control": "no-store" });
    res.end(JSON.stringify({ ...session, board }));
  } catch (error) {
    console.error("Demo setup failed:", error.message);
    res.writeHead(503).end();
  }
}).listen(8080, "0.0.0.0");
