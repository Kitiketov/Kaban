import {
  addColumn,
  addTeamMember,
  createBoard,
  createProject,
  createTask,
  createTeam,
  getAccessibleBoard,
  getBoard,
  getMe,
  listBoards,
  listProjects,
  listTeams,
  loginUser,
  moveTask,
  refreshTokens,
  registerUser,
  searchUsers,
} from "./api.js";

const STORAGE_KEY = "kaban.session";
const DEFAULT_COLUMNS = ["К работе", "В работе", "Готово"];

const authForm = document.querySelector("#auth");
const registerButton = document.querySelector("#register");
const workspace = document.querySelector("#workspace");
const logoutButton = document.querySelector("#logout");
const createBoardButton = document.querySelector("#create-board");
const identity = document.querySelector("#identity");
const openBoardForm = document.querySelector("#open-board");
const inviteForm = document.querySelector("#invite");
const realtimeStatus = document.querySelector("#realtime");
const taskForm = document.querySelector("#create-task");
const taskColumn = taskForm.elements.namedItem("column");
const taskTitle = taskForm.elements.namedItem("title");
const createTaskButton = taskForm.querySelector("button");
const status = document.querySelector("#status");
const board = document.querySelector("#board");

let session = loadSession();
let user;
let currentTeamId;
let currentProjectId;
let snapshot;
let loading = false;
let refreshing = false;
let boardChanged = false;
let connection;
let refreshPromise;
let operation = 0;
let draggedId = null;
let dropTarget = null;

function loadSession() {
  try {
    const raw = localStorage.getItem(STORAGE_KEY);
    return raw ? JSON.parse(raw) : null;
  } catch {
    return null;
  }
}

function saveSession(next) {
  session = next;
  if (next) localStorage.setItem(STORAGE_KEY, JSON.stringify(next));
  else localStorage.removeItem(STORAGE_KEY);
}

function tokenExpired(token) {
  try {
    const payload = token.split(".")[1].replace(/-/g, "+").replace(/_/g, "/");
    const { exp } = JSON.parse(atob(payload));
    return exp <= Date.now() / 1000 + 15;
  } catch {
    return true;
  }
}

async function getValidToken() {
  if (!session) throw new Error("Требуется вход.");
  if (!tokenExpired(session.accessToken)) return session.accessToken;
  if (!refreshPromise) {
    refreshPromise = refreshTokens(session.refreshToken)
      .then((tokens) => {
        saveSession(tokens);
        return tokens.accessToken;
      })
      .finally(() => {
        refreshPromise = undefined;
      });
  }
  return refreshPromise;
}

function updateUiState() {
  const signedIn = Boolean(session && user);
  authForm.hidden = signedIn;
  workspace.hidden = !signedIn;
  logoutButton.hidden = !signedIn;
  createBoardButton.hidden = !signedIn;
  board.hidden = !signedIn || !snapshot;

  for (const el of authForm.querySelectorAll("input, button")) el.disabled = loading;
  logoutButton.disabled = loading;
  createBoardButton.disabled = loading || !signedIn;
  openBoardForm.querySelector("button").disabled = loading || !signedIn;
  inviteForm.querySelector("button").disabled = loading || !currentTeamId;
  createTaskButton.disabled = loading || !signedIn || !snapshot?.columns.length;
}

function setLoading(value) {
  loading = value;
  if (value) operation++;
  updateUiState();
  if (!value) void refreshBoard();
}

function showBoard(next) {
  if (JSON.stringify(snapshot) === JSON.stringify(next)) return false;
  snapshot = next;
  document.querySelector("h1").textContent = next.name;
  updateUiState();
  render();
  return true;
}

function clearWorkspace() {
  void connection?.stop();
  connection = undefined;
  user = undefined;
  currentTeamId = undefined;
  currentProjectId = undefined;
  snapshot = undefined;
  document.querySelector("h1").textContent = "Kaban";
  identity.textContent = "";
  realtimeStatus.textContent = "";
  board.replaceChildren();
  updateUiState();
}

async function createBoardWithColumns(projectId, name, token) {
  const created = await createBoard(projectId, name, token);
  for (const columnName of DEFAULT_COLUMNS) {
    await addColumn(created.id, columnName, token);
  }
  return getBoard(created.id, token);
}

async function ensureDefaultBoard(token) {
  const { teams } = await listTeams(token);
  let teamId = teams[0]?.id;
  if (!teamId) {
    const team = await createTeam("Моя команда", token);
    teamId = team.id;
  }

  const { projects } = await listProjects(teamId, token);
  let projectId = projects[0]?.id;
  if (!projectId) {
    const project = await createProject(teamId, "Первый проект", token);
    projectId = project.id;
  }

  const { boards } = await listBoards(projectId, token);
  const existingBoardId = boards[0]?.id;
  const loaded = existingBoardId
    ? await getBoard(existingBoardId, token)
    : await createBoardWithColumns(projectId, "Моя доска", token);

  return { board: loaded, teamId, projectId };
}

async function loadWorkspace(selectedBoardId = null) {
  setLoading(true);
  try {
    const token = await getValidToken();
    user = await getMe(token);

    const url = new URL(location.href);
    const requestedId = selectedBoardId ?? url.searchParams.get("board");
    let loaded = /^[1-9]\d*$/.test(requestedId) ? await getAccessibleBoard(requestedId, token) : null;

    if (selectedBoardId && !loaded) {
      openBoardForm.elements.namedItem("boardId").value = snapshot?.id ?? "";
      throw new Error(`Доска ${selectedBoardId} недоступна.`);
    }

    if (!loaded) {
      loaded = await ensureDefaultBoard(token);
    }

    currentTeamId = loaded.teamId;
    currentProjectId = loaded.board.projectId;
    identity.textContent = `${user.name} (${user.email}, ID ${user.id}) · Доска ${loaded.board.id} · Команда ${currentTeamId}`;
    openBoardForm.elements.namedItem("boardId").value = loaded.board.id;
    showBoard(loaded.board);
    url.searchParams.set("board", loaded.board.id);
    history.replaceState(null, "", url);
    status.textContent = "Доска загружена.";
    connectBoard(loaded.board.id);
  } catch (error) {
    if (error.status === 401) {
      saveSession(null);
      clearWorkspace();
      status.textContent = "Сессия истекла. Войдите снова.";
    } else {
      status.textContent = `Ошибка: ${error.message}`;
    }
  } finally {
    setLoading(false);
  }
}

async function moveCard(id, columnId, anchorId = null, after = false) {
  if (loading || id === anchorId) return;
  setLoading(true);
  try {
    const token = await getValidToken();
    const columns = snapshot.columns;
    const destination = columns.find((column) => column.id === Number(columnId));
    const tasks = sortedTasks(destination).filter((task) => task.id !== Number(id));
    const anchorIndex = tasks.findIndex((task) => task.id === Number(anchorId));
    const index = anchorIndex < 0 ? tasks.length : anchorIndex + Number(after);
    const result = await moveTask(id, {
      columnId: destination.id,
      prevTaskId: tasks[index - 1]?.id ?? null,
      nextTaskId: tasks[index]?.id ?? null,
    }, token);
    showBoard(await getBoard(snapshot.id, token));
    status.textContent = `Сохранено в API: ${result.name}.`;
  } catch (error) {
    status.textContent = `Не удалось подтвердить перенос. ${error.message}`;
  } finally {
    setLoading(false);
  }
}

function addMoveButton(actions, symbol, label, move) {
  const button = document.createElement("button");
  button.type = "button";
  button.textContent = symbol;
  button.setAttribute("aria-label", label);
  button.disabled = !move;
  if (move) button.addEventListener("click", move);
  actions.append(button);
}

function sortedTasks(column) {
  return [...column.tasks].sort((left, right) => {
    if (left.rank === right.rank) return left.id - right.id;
    return left.rank < right.rank ? -1 : 1;
  });
}

function render() {
  const columns = [...snapshot.columns].sort((left, right) => left.order - right.order);
  const selectedColumn = taskColumn.value;
  taskColumn.replaceChildren(...columns.map((column) => new Option(column.name, column.id)));
  if (columns.some((column) => String(column.id) === selectedColumn)) taskColumn.value = selectedColumn;
  board.replaceChildren();
  columns.forEach((column, columnIndex) => {
    const section = document.createElement("section");
    section.dataset.columnId = column.id;
    const heading = document.createElement("h2");
    heading.textContent = column.name;
    const list = document.createElement("ol");
    const columnCards = sortedTasks(column);

    columnCards.forEach((card, index) => {
      const item = document.createElement("li");
      item.draggable = true;
      item.dataset.cardId = card.id;
      item.textContent = card.name;
      const actions = document.createElement("div");
      actions.className = "actions";
      const previous = columnCards[index - 1];
      const next = columnCards[index + 1];
      const left = columns[columnIndex - 1];
      const right = columns[columnIndex + 1];
      addMoveButton(actions, "←", "В колонку слева", left && (() => moveCard(card.id, left.id)));
      addMoveButton(actions, "↑", "Выше в колонке", previous && (() => moveCard(card.id, column.id, previous.id)));
      addMoveButton(actions, "↓", "Ниже в колонке", next && (() => moveCard(card.id, column.id, next.id, true)));
      addMoveButton(actions, "→", "В колонку справа", right && (() => moveCard(card.id, right.id)));
      item.append(actions);
      list.append(item);
    });

    section.append(heading, list);
    board.append(section);
  });
}

function clearDropTarget() {
  dropTarget?.element.classList.remove(dropTarget.marker);
  dropTarget = null;
}

board.addEventListener("dragstart", (event) => {
  const card = event.target.closest("[data-card-id]");
  if (!card || loading) {
    event.preventDefault();
    return;
  }
  draggedId = card.dataset.cardId;
  event.dataTransfer.setData("text/plain", draggedId);
  event.dataTransfer.effectAllowed = "move";
});

board.addEventListener("dragover", (event) => {
  const column = event.target.closest("[data-column-id]");
  if (!draggedId || !column) return;
  event.preventDefault();
  event.dataTransfer.dropEffect = "move";
  clearDropTarget();
  const card = event.target.closest("[data-card-id]");
  if (card?.dataset.cardId === draggedId) return;
  const rect = card?.getBoundingClientRect();
  const after = Boolean(rect && event.clientY > rect.top + rect.height / 2);
  const marker = card ? (after ? "drop-after" : "drop-before") : "drop-end";
  const element = card ?? column;
  element.classList.add(marker);
  dropTarget = { element, marker, columnId: column.dataset.columnId, anchorId: card?.dataset.cardId, after };
});

board.addEventListener("dragleave", (event) => {
  if (!board.contains(event.relatedTarget)) clearDropTarget();
});

board.addEventListener("drop", (event) => {
  if (!draggedId) return;
  event.preventDefault();
  const target = dropTarget;
  if (target) void moveCard(draggedId, target.columnId, target.anchorId, target.after);
  clearDropTarget();
});

board.addEventListener("dragend", () => {
  draggedId = null;
  clearDropTarget();
  void refreshBoard();
});

authForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  if (loading) return;
  const email = authForm.elements.namedItem("email").value.trim();
  const password = authForm.elements.namedItem("password").value;
  setLoading(true);
  try {
    saveSession(await loginUser(email, password));
  } catch (error) {
    status.textContent = `Не удалось войти. ${error.message}`;
    setLoading(false);
    return;
  }
  await loadWorkspace();
});

registerButton.addEventListener("click", async () => {
  if (loading || !authForm.reportValidity()) return;
  const email = authForm.elements.namedItem("email").value.trim();
  const nameInput = authForm.elements.namedItem("name");
  const name = nameInput.value.trim();
  if (!name) {
    status.textContent = "Для регистрации введите имя.";
    nameInput.focus();
    return;
  }
  const password = authForm.elements.namedItem("password").value;
  setLoading(true);
  try {
    await registerUser(email, name, password);
    saveSession(await loginUser(email, password));
  } catch (error) {
    status.textContent = `Не удалось зарегистрироваться. ${error.message}`;
    setLoading(false);
    return;
  }
  await loadWorkspace();
});

logoutButton.addEventListener("click", () => {
  saveSession(null);
  clearWorkspace();
  status.textContent = "Вы вышли. Войдите или зарегистрируйтесь.";
});

createBoardButton.addEventListener("click", async () => {
  if (loading || !currentProjectId) return;
  setLoading(true);
  try {
    const token = await getValidToken();
    const created = await createBoardWithColumns(currentProjectId, `Доска ${new Date().toLocaleTimeString("ru-RU")}`, token);
    showBoard(created);
    openBoardForm.elements.namedItem("boardId").value = created.id;
    identity.textContent = `${user.name} (${user.email}, ID ${user.id}) · Доска ${created.id} · Команда ${currentTeamId}`;
    const url = new URL(location.href);
    url.searchParams.set("board", created.id);
    history.replaceState(null, "", url);
    status.textContent = `Создана доска ${created.id}.`;
    connectBoard(created.id);
  } catch (error) {
    status.textContent = `Не удалось создать доску. ${error.message}`;
  } finally {
    setLoading(false);
  }
});

openBoardForm.addEventListener("submit", (event) => {
  event.preventDefault();
  void loadWorkspace(openBoardForm.elements.namedItem("boardId").value);
});

inviteForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  if (loading || !currentTeamId) return;
  const queryInput = inviteForm.elements.namedItem("query");
  const query = queryInput.value.trim();
  if (!query) return;
  setLoading(true);
  try {
    const token = await getValidToken();
    const users = await searchUsers(query, token);
    if (!users.length) throw new Error("Пользователь не найден.");
    await addTeamMember(currentTeamId, users[0].id, token);
    queryInput.value = "";
    status.textContent = `В команду добавлен ${users[0].name} (${users[0].email}).`;
  } catch (error) {
    status.textContent = `Не удалось добавить участника. ${error.message}`;
  } finally {
    setLoading(false);
  }
});

taskForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  if (loading || !session || !snapshot) return;
  const name = taskTitle.value.trim();
  if (!name) {
    status.textContent = "Введите название задачи.";
    taskTitle.focus();
    return;
  }
  setLoading(true);
  try {
    const token = await getValidToken();
    await createTask(snapshot.id, name, Number(taskColumn.value), token);
    taskTitle.value = "";
    status.textContent = `Создана задача: ${name}.`;
    showBoard(await getBoard(snapshot.id, token));
  } catch (error) {
    status.textContent = `Не удалось подтвердить создание задачи. ${error.message}`;
  } finally {
    setLoading(false);
  }
});

async function refreshBoard() {
  if (!boardChanged || !snapshot || loading || refreshing || draggedId) return;
  refreshing = true;
  boardChanged = false;
  const startedAt = operation;
  try {
    const token = await getValidToken();
    const next = await getBoard(snapshot.id, token);
    if (operation !== startedAt || draggedId) {
      boardChanged = true;
    } else if (showBoard(next)) {
      status.textContent = "Доска обновлена по сигналу сервера.";
    }
  } catch (error) {
    if (operation === startedAt) status.textContent = `Не удалось обновить доску. ${error.message}`;
  } finally {
    refreshing = false;
    if (boardChanged) void refreshBoard();
  }
}

function connectBoard(boardId) {
  const previous = connection;
  const hub = new signalR.HubConnectionBuilder()
    .withUrl("/hubs/boards", {
      transport: signalR.HttpTransportType.WebSockets,
      accessTokenFactory: () => getValidToken(),
    })
    .build();
  connection = hub;
  void previous?.stop();

  const invalidate = () => {
    if (connection !== hub) return;
    boardChanged = true;
    void refreshBoard();
  };

  hub.on("BoardChanged", (changedBoardId) => {
    if (changedBoardId === boardId) invalidate();
  });

  let retryTimer;
  let accessDenied = false;
  function retry() {
    if (connection !== hub || retryTimer || accessDenied) return;
    realtimeStatus.textContent = "Realtime отключён. Переподключаемся…";
    retryTimer = setTimeout(() => {
      retryTimer = undefined;
      void join();
    }, 3000);
  }

  async function join() {
    if (connection !== hub) return;
    realtimeStatus.textContent = "Подключаем Realtime…";
    try {
      await getValidToken();
      if (connection !== hub) return;
      await hub.start();
      await hub.invoke("JoinBoard", boardId);
      if (connection !== hub) return;
      realtimeStatus.textContent = "Realtime подключён.";
      invalidate();
    } catch (error) {
      if (connection === hub && error.message.includes("Board access denied.")) {
        accessDenied = true;
        realtimeStatus.textContent = "Realtime недоступен: у пользователя нет доступа к этой доске.";
      }
      await hub.stop();
      retry();
    }
  }

  hub.onclose(retry);
  void join();
}

updateUiState();
if (session) {
  void loadWorkspace();
}
