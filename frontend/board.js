import {
  addColumn,
  addTeamMember,
  changeMemberRole,
  createBoard,
  createProject,
  createTask,
  createTeam,
  createTeamRole,
  deleteBoard,
  deleteColumn,
  deleteProject,
  deleteTask,
  deleteTeam,
  getAccessibleBoard,
  getBoard,
  getMe,
  getProject,
  getTeam,
  listBoards,
  listProjects,
  listTeams,
  loginUser,
  moveTask,
  refreshTokens,
  registerUser,
  removeTeamMember,
  renameBoard,
  renameColumn,
  searchUsers,
  updateTask,
} from "./api.js";

const STORAGE_KEY = "kaban.session";
const ROLES_STORAGE_PREFIX = "kaban.roles.";
const DEFAULT_COLUMNS = ["К работе", "В работе", "Готово"];
const PRIORITIES = ["Без приоритета", "Низкий", "Средний", "Высокий", "Очень высокий"];

const titleHeading = document.querySelector("h1");
const refreshSessionButton = document.querySelector("#refresh-session");
const logoutButton = document.querySelector("#logout");
const authForm = document.querySelector("#auth");
const registerButton = document.querySelector("#register");
const workspace = document.querySelector("#workspace");
const identity = document.querySelector("#identity");

const teamSelect = document.querySelector("#team-select");
const createTeamForm = document.querySelector("#create-team");
const deleteTeamButton = document.querySelector("#delete-team");
const openBoardForm = document.querySelector("#open-board");

const projectSelect = document.querySelector("#project-select");
const createProjectForm = document.querySelector("#create-project");
const deleteProjectButton = document.querySelector("#delete-project");

const boardSelect = document.querySelector("#board-select");
const createBoardForm = document.querySelector("#create-board");
const deleteBoardButton = document.querySelector("#delete-board");

const renameBoardForm = document.querySelector("#rename-board");
const addColumnForm = document.querySelector("#add-column");

const searchUsersForm = document.querySelector("#search-users");
const userResultsList = document.querySelector("#user-results");
const createRoleForm = document.querySelector("#create-role");
const rolesDatalist = document.querySelector("#team-roles-datalist");
const teamMembersList = document.querySelector("#team-members");

const realtimeStatus = document.querySelector("#realtime");
const taskForm = document.querySelector("#create-task");
const taskTitle = taskForm.elements.namedItem("title");
const taskColumn = taskForm.elements.namedItem("column");
const taskPriority = taskForm.elements.namedItem("priority");
const taskAssignee = taskForm.elements.namedItem("userId");
const taskDeadline = taskForm.elements.namedItem("deadline");
const taskDescription = taskForm.elements.namedItem("description");
const createTaskButton = taskForm.querySelector('button[type="submit"]');

const status = document.querySelector("#status");
const board = document.querySelector("#board");

let session = loadSession();
let user;
let teams = [];
let currentTeamId;
let currentTeamDetails;
let projects = [];
let currentProjectId;
let currentProject;
let boards = [];
let snapshot;
let userResults = [];

let loading = false;
let refreshing = false;
let boardChanged = false;
let connection;
let stopConnectionCleanup;
let refreshPromise;
let operation = 0;

let draggedId = null;
let dropTarget = null;
let editingColumnId = null;
let editingTaskId = null;
const knownAssignees = new Map();
const customRolesByTeam = new Map();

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

function getStoredRoles(teamId) {
  if (!customRolesByTeam.has(teamId)) {
    let initial = [];
    try {
      const raw = localStorage.getItem(`${ROLES_STORAGE_PREFIX}${teamId}`);
      const parsed = raw ? JSON.parse(raw) : [];
      if (Array.isArray(parsed)) initial = parsed.filter((r) => typeof r === "string" && r.trim());
    } catch {
      initial = [];
    }
    customRolesByTeam.set(teamId, new Set(initial));
  }
  return customRolesByTeam.get(teamId);
}

function addKnownRole(teamId, role) {
  const clean = role?.trim();
  if (!teamId || !clean) return;
  const roles = getStoredRoles(teamId);
  if (!roles.has(clean)) {
    roles.add(clean);
    try {
      localStorage.setItem(`${ROLES_STORAGE_PREFIX}${teamId}`, JSON.stringify([...roles]));
    } catch {
      // ignore storage quota errors
    }
  }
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

async function forceRefreshToken() {
  if (!session?.refreshToken) throw new Error("Требуется вход.");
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

async function getValidToken() {
  if (!session) throw new Error("Требуется вход.");
  if (!tokenExpired(session.accessToken)) return session.accessToken;
  return forceRefreshToken();
}

async function withApiToken(action) {
  const token = await getValidToken();
  try {
    return await action(token);
  } catch (error) {
    if (error.status === 401 && session?.refreshToken) {
      const renewed = await forceRefreshToken();
      return action(renewed);
    }
    throw error;
  }
}

function stopRealtime() {
  if (stopConnectionCleanup) {
    stopConnectionCleanup();
    stopConnectionCleanup = undefined;
  }
  const previous = connection;
  connection = undefined;
  if (previous) void previous.stop();
}

function setFormDisabled(form, disabled) {
  for (const el of form.querySelectorAll("input, select, button")) el.disabled = disabled;
}

function updateIdentityAndUrl() {
  const url = new URL(location.href);
  if (snapshot) {
    titleHeading.textContent = snapshot.name;
    document.title = `${snapshot.name} — Kaban`;
    url.searchParams.set("board", snapshot.id);
    openBoardForm.elements.namedItem("boardId").value = snapshot.id;
    if (document.activeElement !== renameBoardForm.elements.namedItem("name")) {
      renameBoardForm.elements.namedItem("name").value = snapshot.name;
    }
  } else {
    titleHeading.textContent = "Kaban";
    document.title = "Kaban";
    url.searchParams.delete("board");
    openBoardForm.elements.namedItem("boardId").value = "";
    renameBoardForm.elements.namedItem("name").value = "";
  }
  history.replaceState(null, "", url);

  if (!user) {
    identity.textContent = "";
    return;
  }
  const parts = [`${user.name} (${user.email}, ID ${user.id})`];
  if (currentTeamDetails) parts.push(`Команда: ${currentTeamDetails.name} (#${currentTeamDetails.id})`);
  if (currentProject) parts.push(`Проект: ${currentProject.name} (#${currentProject.id})`);
  if (snapshot) parts.push(`Доска: ${snapshot.name} (#${snapshot.id})`);
  identity.textContent = parts.join(" · ");
}

function updateUiState() {
  const signedIn = Boolean(session && user);
  const hasTeam = signedIn && Boolean(currentTeamId);
  const hasProject = hasTeam && Boolean(currentProjectId);
  const hasBoard = signedIn && Boolean(snapshot);
  const hasColumns = hasBoard && snapshot.columns.length > 0;

  authForm.hidden = signedIn;
  workspace.hidden = !signedIn;
  refreshSessionButton.hidden = !signedIn;
  logoutButton.hidden = !signedIn;
  board.hidden = !hasBoard;

  setFormDisabled(authForm, loading);
  refreshSessionButton.disabled = loading || !signedIn;
  logoutButton.disabled = loading;

  teamSelect.disabled = loading || !teams.length;
  setFormDisabled(createTeamForm, loading || !signedIn);
  deleteTeamButton.disabled = loading || !hasTeam;
  setFormDisabled(openBoardForm, loading || !signedIn);

  projectSelect.disabled = loading || !projects.length;
  setFormDisabled(createProjectForm, loading || !hasTeam);
  deleteProjectButton.disabled = loading || !hasProject;

  boardSelect.disabled = loading || !boards.length;
  setFormDisabled(createBoardForm, loading || !hasProject);
  deleteBoardButton.disabled = loading || !hasBoard;

  setFormDisabled(renameBoardForm, loading || !hasBoard);
  setFormDisabled(addColumnForm, loading || !hasBoard);

  setFormDisabled(searchUsersForm, loading || !hasTeam);
  setFormDisabled(createRoleForm, loading || !hasTeam);

  setFormDisabled(taskForm, loading || !hasColumns);
  createTaskButton.disabled = loading || !hasColumns;

  for (const el of teamMembersList.querySelectorAll("input, select, button")) {
    el.disabled = loading || el.dataset.locked === "1";
  }
  for (const btn of userResultsList.querySelectorAll("button")) {
    btn.disabled = loading || btn.dataset.locked === "1";
  }
  for (const el of board.querySelectorAll("input, select, button")) {
    el.disabled = loading || el.dataset.locked === "1";
  }
}

function setRealtime(text, tone = "") {
  realtimeStatus.textContent = text;
  realtimeStatus.className = tone ? `rt-${tone}` : "";
}

function setLoading(value) {
  loading = value;
  if (value) {
    operation++;
    status.classList.remove("is-error");
  }
  updateUiState();
  if (!value) void refreshBoard();
}

function syncSelectors() {
  if (teams.length) {
    teamSelect.replaceChildren(
      ...teams.map((t) => new Option(`${t.name} (#${t.id}, ${t.role})`, t.id)),
    );
    if (currentTeamId && teams.some((t) => t.id === currentTeamId)) {
      teamSelect.value = String(currentTeamId);
    }
  } else {
    teamSelect.replaceChildren(new Option("(нет команд)", ""));
  }

  if (projects.length) {
    projectSelect.replaceChildren(
      ...projects.map((p) => new Option(`${p.name} (#${p.id})`, p.id)),
    );
    if (currentProjectId && projects.some((p) => p.id === currentProjectId)) {
      projectSelect.value = String(currentProjectId);
    }
  } else {
    projectSelect.replaceChildren(new Option("(нет проектов)", ""));
  }

  if (boards.length) {
    boardSelect.replaceChildren(
      ...boards.map((b) => new Option(`${b.name} (#${b.id})`, b.id)),
    );
    if (snapshot && boards.some((b) => b.id === snapshot.id)) {
      boardSelect.value = String(snapshot.id);
    }
  } else {
    boardSelect.replaceChildren(new Option("(нет досок)", ""));
  }
}

function renderAssigneeOptions(selectElement, currentValue = "") {
  const members = currentTeamDetails?.members ?? [];
  const options = [new Option("Не назначен", "")];
  for (const m of members) {
    options.push(new Option(`${m.name} (#${m.userId})`, m.userId));
  }
  const hasCurrent = currentValue !== "" && currentValue !== null && currentValue !== undefined;
  const numeric = hasCurrent ? Number(currentValue) : null;
  if (numeric && !members.some((m) => m.userId === numeric)) {
    options.push(new Option(`Пользователь #${numeric}`, numeric));
  }
  selectElement.replaceChildren(...options);
  selectElement.value = hasCurrent ? String(currentValue) : "";
}

function renderTeamPanel() {
  const members = currentTeamDetails?.members ?? [];
  const roleSet = new Set(["owner", "member"]);
  if (currentTeamId) {
    for (const r of getStoredRoles(currentTeamId)) roleSet.add(r);
  }
  for (const m of members) {
    if (m.role) {
      roleSet.add(m.role);
      if (currentTeamId) addKnownRole(currentTeamId, m.role);
    }
  }

  rolesDatalist.replaceChildren(...[...roleSet].map((role) => {
    const opt = document.createElement("option");
    opt.value = role;
    return opt;
  }));

  if (!members.length) {
    const empty = document.createElement("li");
    empty.className = "meta";
    empty.textContent = currentTeamId ? "В команде нет участников." : "Команда не выбрана.";
    teamMembersList.replaceChildren(empty);
  } else {
    teamMembersList.replaceChildren(...members.map((member) => {
      const li = document.createElement("li");
      const text = document.createElement("span");
      const selfTag = member.userId === user?.id ? " [вы]" : "";
      text.textContent = `${member.name} (${member.email}, ID ${member.userId})${selfTag} — `;

      const roleForm = document.createElement("form");
      const roleInput = document.createElement("input");
      roleInput.name = "role";
      roleInput.setAttribute("list", "team-roles-datalist");
      roleInput.value = member.role;
      roleInput.required = true;
      roleInput.maxLength = 64;
      roleInput.style.width = "120px";

      const roleSubmit = document.createElement("button");
      roleSubmit.type = "submit";
      roleSubmit.textContent = "Сменить роль";
      roleSubmit.disabled = loading;

      roleForm.append(roleInput, roleSubmit);
      roleForm.addEventListener("submit", async (event) => {
        event.preventDefault();
        if (loading || !currentTeamId) return;
        const nextRole = roleInput.value.trim();
        if (!nextRole) return;
        setLoading(true);
        try {
          await withApiToken(async (token) => {
            const changed = await changeMemberRole(currentTeamId, member.userId, nextRole, token);
            addKnownRole(currentTeamId, changed.role);
            await reloadTeamContext(token);
            status.textContent = `Роль ${member.name} изменена на «${changed.role}».`;
          });
        } catch (error) {
          handleActionError("Не удалось изменить роль.", error);
        } finally {
          setLoading(false);
        }
      });

      const removeBtn = document.createElement("button");
      removeBtn.type = "button";
      removeBtn.className = "danger";
      removeBtn.textContent = "Удалить";
      removeBtn.dataset.locked = members.length <= 1 ? "1" : "0";
      removeBtn.disabled = loading || members.length <= 1;
      if (members.length <= 1) removeBtn.title = "Нельзя удалить последнего участника команды";
      removeBtn.addEventListener("click", async () => {
        if (loading || !currentTeamId) return;
        if (!confirm(`Удалить ${member.name} из команды?`)) return;
        setLoading(true);
        try {
          await withApiToken(async (token) => {
            await removeTeamMember(currentTeamId, member.userId, token);
            if (member.userId === user?.id) {
              await reloadAllFromTeams(token);
              status.textContent = "Вы покинули команду.";
            } else {
              await reloadTeamContext(token);
              status.textContent = `Участник ${member.name} удалён из команды.`;
            }
          });
        } catch (error) {
          handleActionError("Не удалось удалить участника.", error);
        } finally {
          setLoading(false);
        }
      });

      li.append(text, roleForm, removeBtn);
      return li;
    }));
  }

  renderUserSearchResults();
  const prevAssignee = taskAssignee.value;
  renderAssigneeOptions(taskAssignee, prevAssignee);
}

function renderUserSearchResults() {
  if (!userResults.length) {
    userResultsList.replaceChildren();
    return;
  }
  const memberIds = new Set((currentTeamDetails?.members ?? []).map((m) => m.userId));
  userResultsList.replaceChildren(...userResults.map((found) => {
    const li = document.createElement("li");
    const info = document.createElement("span");
    info.textContent = `${found.name} (${found.email}, ID ${found.id})`;
    const addBtn = document.createElement("button");
    addBtn.type = "button";
    const already = memberIds.has(found.id);
    addBtn.textContent = already ? "В команде" : "Добавить в команду";
    addBtn.dataset.locked = (!currentTeamId || already) ? "1" : "0";
    addBtn.disabled = loading || !currentTeamId || already;
    addBtn.addEventListener("click", async () => {
      if (loading || !currentTeamId || already) return;
      setLoading(true);
      try {
        await withApiToken(async (token) => {
          await addTeamMember(currentTeamId, found.id, token);
          await reloadTeamContext(token);
          status.textContent = `В команду добавлен ${found.name} (${found.email}).`;
        });
      } catch (error) {
        handleActionError("Не удалось добавить участника.", error);
      } finally {
        setLoading(false);
      }
    });
    li.append(info, addBtn);
    return li;
  }));
}

function showBoard(next, { forceRender = false } = {}) {
  const changed = JSON.stringify(snapshot) !== JSON.stringify(next);
  if (!changed && !forceRender) return false;
  snapshot = next;
  if (next) {
    if (editingColumnId !== null && !next.columns.some((c) => c.id === editingColumnId)) {
      editingColumnId = null;
    }
    const allTaskIds = new Set(next.columns.flatMap((c) => c.tasks.map((t) => t.id)));
    if (editingTaskId !== null && !allTaskIds.has(editingTaskId)) {
      editingTaskId = null;
    }
  } else {
    editingColumnId = null;
    editingTaskId = null;
  }
  updateIdentityAndUrl();
  updateUiState();
  if (next) render();
  else {
    taskColumn.replaceChildren();
    board.replaceChildren();
  }
  return changed;
}

function clearWorkspace() {
  stopRealtime();
  user = undefined;
  teams = [];
  currentTeamId = undefined;
  currentTeamDetails = undefined;
  projects = [];
  currentProjectId = undefined;
  currentProject = undefined;
  boards = [];
  snapshot = undefined;
  userResults = [];
  editingColumnId = null;
  editingTaskId = null;
  knownAssignees.clear();

  syncSelectors();
  renderTeamPanel();
  updateIdentityAndUrl();
  setRealtime("");
  board.replaceChildren();
  updateUiState();
}

function handleActionError(prefix, error) {
  if (error.status === 401) {
    saveSession(null);
    clearWorkspace();
    status.textContent = "Сессия истекла. Войдите снова.";
    status.classList.add("is-error");
  } else {
    status.textContent = `${prefix} ${error.message}`;
    status.classList.add("is-error");
  }
}

async function createBoardWithColumns(projectId, name, withDefaultColumns, token) {
  const created = await createBoard(projectId, name, token);
  if (withDefaultColumns) {
    for (const columnName of DEFAULT_COLUMNS) {
      await addColumn(created.id, columnName, token);
    }
  }
  return getBoard(created.id, token);
}

async function ensureDefaultBoard(token) {
  const team = await createTeam("Моя команда", token);
  const project = await createProject(team.id, "Первый проект", token);
  const createdBoard = await createBoardWithColumns(project.id, "Моя доска", true, token);
  return { teamId: team.id, projectId: project.id, board: createdBoard };
}

async function activateBoard(boardData, token) {
  const sameBoard = snapshot?.id === boardData.id;
  boardChanged = false;
  showBoard(boardData, { forceRender: true });
  syncSelectors();
  renderTeamPanel();
  if (!sameBoard) {
    connectBoard(boardData.id);
  }
  if (!token) return;
  updateUiState();
}

async function loadProjectSelection(projectId, token, preferredBoard = null) {
  currentProjectId = projectId;
  currentProject = projectId ? await getProject(projectId, token) : undefined;
  boards = projectId ? (await listBoards(projectId, token)).boards : [];

  let activeBoard = preferredBoard;
  if (!activeBoard && boards.length) {
    activeBoard = await getBoard(boards[0].id, token);
  }

  if (activeBoard) {
    await activateBoard(activeBoard, token);
  } else {
    stopRealtime();
    setRealtime("На проекте пока нет досок");
    showBoard(undefined, { forceRender: true });
    syncSelectors();
    renderTeamPanel();
  }
}

async function loadTeamSelection(teamId, token, preferredProjectId = null, preferredBoard = null) {
  currentTeamId = teamId;
  currentTeamDetails = teamId ? await getTeam(teamId, token) : undefined;
  projects = teamId ? (await listProjects(teamId, token)).projects : [];

  const targetProjectId =
    preferredProjectId && projects.some((p) => p.id === preferredProjectId)
      ? preferredProjectId
      : projects[0]?.id;

  if (targetProjectId) {
    await loadProjectSelection(targetProjectId, token, preferredBoard);
  } else {
    stopRealtime();
    setRealtime("");
    currentProjectId = undefined;
    currentProject = undefined;
    boards = [];
    showBoard(undefined, { forceRender: true });
    syncSelectors();
    renderTeamPanel();
  }
}

async function reloadTeamContext(token) {
  teams = (await listTeams(token)).teams;
  if (currentTeamId) {
    currentTeamDetails = await getTeam(currentTeamId, token);
  }
  syncSelectors();
  renderTeamPanel();
  updateIdentityAndUrl();
}

async function reloadAllFromTeams(token) {
  teams = (await listTeams(token)).teams;
  if (teams.length) {
    await loadTeamSelection(teams[0].id, token);
  } else {
    currentTeamId = undefined;
    currentTeamDetails = undefined;
    projects = [];
    currentProjectId = undefined;
    currentProject = undefined;
    boards = [];
    stopRealtime();
    setRealtime("");
    showBoard(undefined, { forceRender: true });
    syncSelectors();
    renderTeamPanel();
  }
}

async function loadWorkspace(selectedBoardId = null) {
  setLoading(true);
  try {
    await withApiToken(async (token) => {
      try {
        user = await getMe(token);
      } catch (error) {
        if (error.status === 404) {
          const stale = new Error("Сессия устарела.");
          stale.status = 401;
          throw stale;
        }
        throw error;
      }
      teams = (await listTeams(token)).teams;

      const url = new URL(location.href);
      const requestedId = String(selectedBoardId ?? url.searchParams.get("board") ?? "").trim();
      const validId = /^[1-9]\d*$/.test(requestedId) && Number(requestedId) <= 2147483647;
      let accessed = validId ? await getAccessibleBoard(requestedId, token) : null;

      if (selectedBoardId && !accessed) {
        openBoardForm.elements.namedItem("boardId").value = snapshot?.id ?? "";
        throw new Error(`Доска ${selectedBoardId} не найдена или недоступна.`);
      }

      if (accessed) {
        await loadTeamSelection(accessed.teamId, token, accessed.board.projectId, accessed.board);
        status.textContent = `Загружена доска «${accessed.board.name}».`;
        return;
      }

      if (!teams.length) {
        const created = await ensureDefaultBoard(token);
        teams = (await listTeams(token)).teams;
        await loadTeamSelection(created.teamId, token, created.projectId, created.board);
        status.textContent = "Создано стартовое рабочее пространство.";
        return;
      }

      await loadTeamSelection(teams[0].id, token);
      status.textContent = snapshot ? "Рабочее пространство загружено." : "Команда загружена. Создайте проект или доску.";
    });
  } catch (error) {
    handleActionError("Ошибка:", error);
  } finally {
    setLoading(false);
  }
}

function toLocalInputValue(iso) {
  if (!iso) return "";
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return "";
  const pad = (n) => String(n).padStart(2, "0");
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}`;
}

function toUtcIsoOrNull(localValue) {
  if (!localValue) return null;
  const date = new Date(localValue);
  return Number.isNaN(date.getTime()) ? null : date.toISOString();
}

function formatDeadline(iso) {
  if (!iso) return "";
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return "";
  return date.toLocaleString("ru-RU", { dateStyle: "short", timeStyle: "short" });
}

function sortedTasks(column) {
  return [...column.tasks].sort((left, right) => {
    if (left.rank === right.rank) return left.id - right.id;
    return left.rank < right.rank ? -1 : 1;
  });
}

async function moveCard(id, columnId, anchorId = null, after = false) {
  const numericId = Number(id);
  if (loading || (anchorId !== null && anchorId !== undefined && numericId === Number(anchorId))) return;

  const columns = snapshot?.columns ?? [];
  const destination = columns.find((column) => column.id === Number(columnId));
  if (!destination) return;

  const original = sortedTasks(destination);
  const withoutMoved = original.filter((task) => task.id !== numericId);
  const anchorIndex = withoutMoved.findIndex((task) => task.id === Number(anchorId));
  const index = anchorIndex < 0 ? withoutMoved.length : anchorIndex + Number(after);
  const prevTaskId = withoutMoved[index - 1]?.id ?? null;
  const nextTaskId = withoutMoved[index]?.id ?? null;

  const originalIndex = original.findIndex((task) => task.id === numericId);
  if (
    originalIndex >= 0 &&
    (original[originalIndex - 1]?.id ?? null) === prevTaskId &&
    (original[originalIndex + 1]?.id ?? null) === nextTaskId
  ) {
    return;
  }

  setLoading(true);
  try {
    await withApiToken(async (token) => {
      const result = await moveTask(numericId, {
        columnId: destination.id,
        prevTaskId,
        nextTaskId,
      }, token);
      if (result.userId !== undefined && result.userId !== null) {
        knownAssignees.set(result.id, result.userId);
      }
      showBoard(await getBoard(snapshot.id, token));
      status.textContent = `Перемещено: ${result.name}.`;
    });
  } catch (error) {
    handleActionError("Не удалось подтвердить перенос.", error);
  } finally {
    setLoading(false);
  }
}

function addMoveButton(actions, symbol, label, move) {
  const button = document.createElement("button");
  button.type = "button";
  button.className = "icon-btn";
  button.textContent = symbol;
  button.setAttribute("aria-label", label);
  button.dataset.locked = move ? "0" : "1";
  button.disabled = loading || !move;
  if (move) button.addEventListener("click", move);
  actions.append(button);
}

function getAssigneeName(assigneeId) {
  if (!assigneeId) return null;
  const member = currentTeamDetails?.members?.find((m) => m.userId === assigneeId);
  return member ? member.name : `ID ${assigneeId}`;
}

function createTaskEditForm(card, columns) {
  const form = document.createElement("form");
  form.className = "inline-form";

  const nameInput = document.createElement("input");
  nameInput.name = "name";
  nameInput.value = card.name;
  nameInput.required = true;
  nameInput.maxLength = 64;
  const nameLabel = document.createElement("label");
  nameLabel.textContent = "Название";
  nameLabel.append(nameInput);

  const colSelect = document.createElement("select");
  colSelect.name = "columnId";
  for (const col of columns) colSelect.append(new Option(col.name, col.id));
  colSelect.value = String(card.columnId);
  const colLabel = document.createElement("label");
  colLabel.textContent = "Колонка";
  colLabel.append(colSelect);

  const prioSelect = document.createElement("select");
  prioSelect.name = "priority";
  PRIORITIES.forEach((label, idx) => prioSelect.append(new Option(label, idx)));
  prioSelect.value = String(card.priority ?? 0);
  const prioLabel = document.createElement("label");
  prioLabel.textContent = "Приоритет";
  prioLabel.append(prioSelect);

  const userSelect = document.createElement("select");
  userSelect.name = "userId";
  const currentAssignee = card.userId ?? knownAssignees.get(card.id) ?? "";
  renderAssigneeOptions(userSelect, currentAssignee);
  const userLabel = document.createElement("label");
  userLabel.textContent = "Исполнитель";
  userLabel.append(userSelect);

  const deadlineInput = document.createElement("input");
  deadlineInput.name = "deadline";
  deadlineInput.type = "datetime-local";
  deadlineInput.value = toLocalInputValue(card.deadline);
  const deadlineLabel = document.createElement("label");
  deadlineLabel.textContent = "Дедлайн";
  deadlineLabel.append(deadlineInput);

  const descInput = document.createElement("input");
  descInput.name = "description";
  descInput.maxLength = 2000;
  descInput.value = card.description ?? "";
  const descLabel = document.createElement("label");
  descLabel.textContent = "Описание";
  descLabel.append(descInput);

  const controls = document.createElement("div");
  controls.className = "actions";
  const saveBtn = document.createElement("button");
  saveBtn.type = "submit";
  saveBtn.className = "primary";
  saveBtn.textContent = "Сохранить";
  const cancelBtn = document.createElement("button");
  cancelBtn.type = "button";
  cancelBtn.textContent = "Отмена";
  cancelBtn.addEventListener("click", () => {
    editingTaskId = null;
    render();
    void refreshBoard();
  });
  controls.append(saveBtn, cancelBtn);

  form.append(nameLabel, colLabel, prioLabel, userLabel, deadlineLabel, descLabel, controls);
  form.addEventListener("submit", async (event) => {
    event.preventDefault();
    if (loading) return;
    const cleanName = nameInput.value.trim();
    if (!cleanName) {
      status.textContent = "Введите название задачи.";
      nameInput.focus();
      return;
    }
    const chosenUserId = userSelect.value ? Number(userSelect.value) : null;
    const payload = {
      name: cleanName,
      description: descInput.value.trim() || null,
      priority: Number(prioSelect.value),
      deadline: toUtcIsoOrNull(deadlineInput.value),
      userId: chosenUserId,
      columnId: Number(colSelect.value),
      tagIds: card.tagIds ?? null,
    };

    setLoading(true);
    try {
      await withApiToken(async (token) => {
        const updated = await updateTask(card.id, payload, token);
        if (chosenUserId !== null) knownAssignees.set(card.id, chosenUserId);
        else knownAssignees.delete(card.id);
        editingTaskId = null;
        const freshBoard = await getBoard(snapshot.id, token);
        showBoard(freshBoard, { forceRender: true });
        status.textContent = `Задача обновлена: ${updated.name}.`;
      });
    } catch (error) {
      handleActionError("Не удалось обновить задачу.", error);
    } finally {
      setLoading(false);
    }
  });

  return form;
}

function render() {
  if (!snapshot) return;
  const columns = [...snapshot.columns].sort((left, right) => left.order - right.order || left.id - right.id);
  const selectedColumn = taskColumn.value;
  taskColumn.replaceChildren(...columns.map((column) => new Option(column.name, column.id)));
  if (columns.some((column) => String(column.id) === selectedColumn)) {
    taskColumn.value = selectedColumn;
  }

  board.replaceChildren();
  if (!columns.length) {
    const emptyNotice = document.createElement("p");
    emptyNotice.className = "meta";
    emptyNotice.textContent = "На этой доске пока нет колонок. Добавьте первую колонку выше.";
    board.append(emptyNotice);
    return;
  }

  columns.forEach((column, columnIndex) => {
    const section = document.createElement("section");
    section.dataset.columnId = column.id;
    const columnCards = sortedTasks(column);

    const head = document.createElement("div");
    head.className = "col-head";

    if (editingColumnId === column.id) {
      const form = document.createElement("form");
      form.className = "inline-form";
      form.style.width = "100%";

      const input = document.createElement("input");
      input.name = "name";
      input.value = column.name;
      input.required = true;
      input.maxLength = 64;

      const actions = document.createElement("div");
      actions.className = "actions";
      const saveBtn = document.createElement("button");
      saveBtn.type = "submit";
      saveBtn.className = "primary";
      saveBtn.textContent = "Сохранить";
      const cancelBtn = document.createElement("button");
      cancelBtn.type = "button";
      cancelBtn.textContent = "Отмена";
      cancelBtn.addEventListener("click", () => {
        editingColumnId = null;
        render();
        void refreshBoard();
      });
      actions.append(saveBtn, cancelBtn);
      form.append(input, actions);

      form.addEventListener("submit", async (event) => {
        event.preventDefault();
        if (loading) return;
        const cleanName = input.value.trim();
        if (!cleanName) {
          status.textContent = "Введите название колонки.";
          input.focus();
          return;
        }
        setLoading(true);
        try {
          await withApiToken(async (token) => {
            const renamed = await renameColumn(column.id, cleanName, token);
            editingColumnId = null;
            showBoard(await getBoard(snapshot.id, token), { forceRender: true });
            status.textContent = `Колонка переименована в «${renamed.name}».`;
          });
        } catch (error) {
          handleActionError("Не удалось переименовать колонку.", error);
        } finally {
          setLoading(false);
        }
      });

      head.append(form);
    } else {
      const heading = document.createElement("h2");
      heading.append(document.createTextNode(column.name));
      const countBadge = document.createElement("span");
      countBadge.className = "col-count";
      countBadge.textContent = String(columnCards.length);
      heading.append(countBadge);

      const colActions = document.createElement("div");
      colActions.className = "actions-group";

      const editColBtn = document.createElement("button");
      editColBtn.type = "button";
      editColBtn.className = "icon-btn";
      editColBtn.textContent = "✎";
      editColBtn.setAttribute("aria-label", `Переименовать колонку ${column.name}`);
      editColBtn.addEventListener("click", () => {
        if (loading) return;
        editingColumnId = column.id;
        editingTaskId = null;
        render();
      });

      const deleteColBtn = document.createElement("button");
      deleteColBtn.type = "button";
      deleteColBtn.className = "icon-btn danger";
      deleteColBtn.textContent = "×";
      deleteColBtn.setAttribute("aria-label", `Удалить колонку ${column.name}`);
      deleteColBtn.addEventListener("click", async () => {
        if (loading) return;
        const suffix = columnCards.length ? ` и все её задачи (${columnCards.length})` : "";
        if (!confirm(`Удалить колонку «${column.name}»${suffix}?`)) return;
        setLoading(true);
        try {
          await withApiToken(async (token) => {
            await deleteColumn(column.id, token);
            showBoard(await getBoard(snapshot.id, token), { forceRender: true });
            status.textContent = `Колонка «${column.name}» удалена.`;
          });
        } catch (error) {
          handleActionError("Не удалось удалить колонку.", error);
        } finally {
          setLoading(false);
        }
      });

      colActions.append(editColBtn, deleteColBtn);
      head.append(heading, colActions);
    }

    const list = document.createElement("ol");
    columnCards.forEach((card, index) => {
      const item = document.createElement("li");
      item.className = "card";
      item.dataset.cardId = card.id;

      if (editingTaskId === card.id) {
        item.draggable = false;
        item.classList.add("editing");
        item.append(createTaskEditForm(card, columns));
      } else {
        item.draggable = true;

        const cardTitle = document.createElement("div");
        cardTitle.className = "card-title";
        cardTitle.textContent = card.name;
        item.append(cardTitle);

        const chips = [];
        if (card.priority > 0) {
          const prio = document.createElement("span");
          prio.className = `chip prio-${card.priority}`;
          prio.textContent = PRIORITIES[card.priority] ?? `Приоритет ${card.priority}`;
          chips.push(prio);
        }
        const assigneeId = card.userId ?? knownAssignees.get(card.id) ?? null;
        const assigneeName = getAssigneeName(assigneeId);
        if (assigneeName) {
          const who = document.createElement("span");
          who.className = "chip";
          who.textContent = `Исп.: ${assigneeName}`;
          chips.push(who);
        }
        const deadlineLabel = formatDeadline(card.deadline);
        if (deadlineLabel) {
          const due = document.createElement("span");
          due.className = "chip";
          due.textContent = `До ${deadlineLabel}`;
          chips.push(due);
        }
        if (chips.length) {
          const metaDiv = document.createElement("div");
          metaDiv.className = "card-meta";
          metaDiv.append(...chips);
          item.append(metaDiv);
        }

        if (card.description) {
          const descDiv = document.createElement("div");
          descDiv.className = "card-desc";
          descDiv.textContent = card.description;
          item.append(descDiv);
        }

        const actions = document.createElement("div");
        actions.className = "actions";
        const moveGroup = document.createElement("div");
        moveGroup.className = "actions-group";
        const manageGroup = document.createElement("div");
        manageGroup.className = "actions-group";

        const previous = columnCards[index - 1];
        const next = columnCards[index + 1];
        const left = columns[columnIndex - 1];
        const right = columns[columnIndex + 1];

        addMoveButton(moveGroup, "←", "В колонку слева", left && (() => moveCard(card.id, left.id)));
        addMoveButton(moveGroup, "↑", "Выше в колонке", previous && (() => moveCard(card.id, column.id, previous.id)));
        addMoveButton(moveGroup, "↓", "Ниже в колонке", next && (() => moveCard(card.id, column.id, next.id, true)));
        addMoveButton(moveGroup, "→", "В колонку справа", right && (() => moveCard(card.id, right.id)));

        const editBtn = document.createElement("button");
        editBtn.type = "button";
        editBtn.className = "icon-btn";
        editBtn.textContent = "✎";
        editBtn.setAttribute("aria-label", `Редактировать задачу ${card.name}`);
        editBtn.addEventListener("click", () => {
          if (loading) return;
          editingTaskId = card.id;
          editingColumnId = null;
          render();
        });

        const deleteBtn = document.createElement("button");
        deleteBtn.type = "button";
        deleteBtn.className = "icon-btn danger";
        deleteBtn.textContent = "×";
        deleteBtn.setAttribute("aria-label", `Удалить задачу ${card.name}`);
        deleteBtn.addEventListener("click", async () => {
          if (loading) return;
          if (!confirm(`Удалить задачу «${card.name}»?`)) return;
          setLoading(true);
          try {
            await withApiToken(async (token) => {
              await deleteTask(card.id, token);
              knownAssignees.delete(card.id);
              showBoard(await getBoard(snapshot.id, token), { forceRender: true });
              status.textContent = `Задача «${card.name}» удалена.`;
            });
          } catch (error) {
            handleActionError("Не удалось удалить задачу.", error);
          } finally {
            setLoading(false);
          }
        });

        manageGroup.append(editBtn, deleteBtn);
        actions.append(moveGroup, manageGroup);
        item.append(actions);
      }

      list.append(item);
    });

    section.append(head, list);
    board.append(section);
  });
}

function clearDropTarget() {
  dropTarget?.element.classList.remove(dropTarget.marker);
  dropTarget = null;
}

board.addEventListener("dragstart", (event) => {
  const card = event.target.closest("[data-card-id]");
  if (!card || loading || editingTaskId !== null || editingColumnId !== null) {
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
    status.classList.add("is-error");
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
    status.classList.add("is-error");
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
    status.classList.add("is-error");
    setLoading(false);
    return;
  }
  await loadWorkspace();
});

refreshSessionButton.addEventListener("click", async () => {
  if (loading || !session) return;
  setLoading(true);
  try {
    await forceRefreshToken();
    status.textContent = "Токены доступа обновлены.";
  } catch (error) {
    handleActionError("Не удалось обновить токен.", error);
  } finally {
    setLoading(false);
  }
});

logoutButton.addEventListener("click", () => {
  saveSession(null);
  clearWorkspace();
  status.textContent = "Вы вышли. Войдите или зарегистрируйтесь.";
});

teamSelect.addEventListener("change", async () => {
  const nextId = Number(teamSelect.value);
  if (loading || !nextId || nextId === currentTeamId) return;
  setLoading(true);
  try {
    await withApiToken((token) => loadTeamSelection(nextId, token));
    status.textContent = `Выбрана команда ${currentTeamDetails?.name ?? nextId}.`;
  } catch (error) {
    handleActionError("Не удалось переключить команду.", error);
  } finally {
    setLoading(false);
  }
});

createTeamForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  if (loading) return;
  const input = createTeamForm.elements.namedItem("name");
  const name = input.value.trim();
  if (!name) {
    input.focus();
    return;
  }
  setLoading(true);
  try {
    await withApiToken(async (token) => {
      const created = await createTeam(name, token);
      input.value = "";
      teams = (await listTeams(token)).teams;
      await loadTeamSelection(created.id, token);
      status.textContent = `Создана команда «${created.name}».`;
    });
  } catch (error) {
    handleActionError("Не удалось создать команду.", error);
  } finally {
    setLoading(false);
  }
});

deleteTeamButton.addEventListener("click", async () => {
  if (loading || !currentTeamId) return;
  if (!confirm(`Удалить команду «${currentTeamDetails?.name ?? currentTeamId}» и все её проекты/доски?`)) return;
  setLoading(true);
  try {
    await withApiToken(async (token) => {
      const deletedName = currentTeamDetails?.name ?? currentTeamId;
      await deleteTeam(currentTeamId, token);
      await reloadAllFromTeams(token);
      status.textContent = `Команда «${deletedName}» удалена.`;
    });
  } catch (error) {
    handleActionError("Не удалось удалить команду.", error);
  } finally {
    setLoading(false);
  }
});

projectSelect.addEventListener("change", async () => {
  const nextId = Number(projectSelect.value);
  if (loading || !nextId || nextId === currentProjectId) return;
  setLoading(true);
  try {
    await withApiToken((token) => loadProjectSelection(nextId, token));
    status.textContent = `Выбран проект ${currentProject?.name ?? nextId}.`;
  } catch (error) {
    handleActionError("Не удалось переключить проект.", error);
  } finally {
    setLoading(false);
  }
});

createProjectForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  if (loading || !currentTeamId) return;
  const input = createProjectForm.elements.namedItem("name");
  const name = input.value.trim();
  if (!name) {
    input.focus();
    return;
  }
  setLoading(true);
  try {
    await withApiToken(async (token) => {
      const created = await createProject(currentTeamId, name, token);
      input.value = "";
      projects = (await listProjects(currentTeamId, token)).projects;
      await loadProjectSelection(created.id, token);
      status.textContent = `Создан проект «${created.name}».`;
    });
  } catch (error) {
    handleActionError("Не удалось создать проект.", error);
  } finally {
    setLoading(false);
  }
});

deleteProjectButton.addEventListener("click", async () => {
  if (loading || !currentProjectId || !currentTeamId) return;
  if (!confirm(`Удалить проект «${currentProject?.name ?? currentProjectId}» и все его доски?`)) return;
  setLoading(true);
  try {
    await withApiToken(async (token) => {
      const deletedName = currentProject?.name ?? currentProjectId;
      await deleteProject(currentProjectId, token);
      await loadTeamSelection(currentTeamId, token);
      status.textContent = `Проект «${deletedName}» удалён.`;
    });
  } catch (error) {
    handleActionError("Не удалось удалить проект.", error);
  } finally {
    setLoading(false);
  }
});

boardSelect.addEventListener("change", async () => {
  const nextId = Number(boardSelect.value);
  if (loading || !nextId || nextId === snapshot?.id) return;
  setLoading(true);
  try {
    await withApiToken(async (token) => {
      const loaded = await getBoard(nextId, token);
      await activateBoard(loaded, token);
      status.textContent = `Открыта доска «${loaded.name}».`;
    });
  } catch (error) {
    handleActionError("Не удалось переключить доску.", error);
  } finally {
    setLoading(false);
  }
});

createBoardForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  if (loading || !currentProjectId) return;
  const input = createBoardForm.elements.namedItem("name");
  const withDefaults = createBoardForm.elements.namedItem("withDefaults").checked;
  const name = input.value.trim();
  if (!name) {
    input.focus();
    return;
  }
  setLoading(true);
  try {
    await withApiToken(async (token) => {
      const created = await createBoardWithColumns(currentProjectId, name, withDefaults, token);
      input.value = "";
      boards = (await listBoards(currentProjectId, token)).boards;
      await activateBoard(created, token);
      status.textContent = `Создана доска «${created.name}» (#${created.id}).`;
    });
  } catch (error) {
    handleActionError("Не удалось создать доску.", error);
  } finally {
    setLoading(false);
  }
});

deleteBoardButton.addEventListener("click", async () => {
  if (loading || !snapshot || !currentProjectId) return;
  if (!confirm(`Удалить доску «${snapshot.name}» (#${snapshot.id})?`)) return;
  setLoading(true);
  try {
    await withApiToken(async (token) => {
      const deletedName = snapshot.name;
      await deleteBoard(snapshot.id, token);
      await loadProjectSelection(currentProjectId, token);
      status.textContent = `Доска «${deletedName}» удалена.`;
    });
  } catch (error) {
    handleActionError("Не удалось удалить доску.", error);
  } finally {
    setLoading(false);
  }
});

openBoardForm.addEventListener("submit", (event) => {
  event.preventDefault();
  if (loading) return;
  void loadWorkspace(openBoardForm.elements.namedItem("boardId").value);
});

renameBoardForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  if (loading || !snapshot) return;
  const input = renameBoardForm.elements.namedItem("name");
  const name = input.value.trim();
  if (!name) {
    input.focus();
    return;
  }
  setLoading(true);
  try {
    await withApiToken(async (token) => {
      const updated = await renameBoard(snapshot.id, name, token);
      input.value = updated.name;
      if (currentProjectId) {
        boards = (await listBoards(currentProjectId, token)).boards;
      }
      const refreshed = await getBoard(snapshot.id, token);
      showBoard(refreshed, { forceRender: true });
      syncSelectors();
      status.textContent = `Доска переименована в «${updated.name}».`;
    });
  } catch (error) {
    handleActionError("Не удалось переименовать доску.", error);
  } finally {
    setLoading(false);
  }
});

addColumnForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  if (loading || !snapshot) return;
  const input = addColumnForm.elements.namedItem("name");
  const name = input.value.trim();
  if (!name) {
    input.focus();
    return;
  }
  setLoading(true);
  try {
    await withApiToken(async (token) => {
      const created = await addColumn(snapshot.id, name, token);
      input.value = "";
      showBoard(await getBoard(snapshot.id, token), { forceRender: true });
      status.textContent = `Добавлена колонка «${created.name}».`;
    });
  } catch (error) {
    handleActionError("Не удалось добавить колонку.", error);
  } finally {
    setLoading(false);
  }
});

searchUsersForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  if (loading || !currentTeamId) return;
  const queryInput = searchUsersForm.elements.namedItem("query");
  const limitInput = searchUsersForm.elements.namedItem("limit");
  const query = queryInput.value.trim();
  const limit = Math.min(100, Math.max(1, Number(limitInput.value) || 10));
  if (!query) {
    queryInput.focus();
    return;
  }
  setLoading(true);
  try {
    await withApiToken(async (token) => {
      userResults = await searchUsers(query, limit, token);
      renderUserSearchResults();
      status.textContent = userResults.length
        ? `Найдено пользователей: ${userResults.length}.`
        : "Пользователи не найдены.";
    });
  } catch (error) {
    handleActionError("Не удалось найти пользователей.", error);
  } finally {
    setLoading(false);
  }
});

createRoleForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  if (loading || !currentTeamId) return;
  const input = createRoleForm.elements.namedItem("role");
  const role = input.value.trim();
  if (!role) {
    input.focus();
    return;
  }
  setLoading(true);
  try {
    await withApiToken(async (token) => {
      const created = await createTeamRole(currentTeamId, role, token);
      input.value = "";
      addKnownRole(currentTeamId, created.role);
      renderTeamPanel();
      status.textContent = `Создана роль «${created.role}».`;
    });
  } catch (error) {
    handleActionError("Не удалось создать роль.", error);
  } finally {
    setLoading(false);
  }
});

taskForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  if (loading || !session || !snapshot || !snapshot.columns.length) return;
  const name = taskTitle.value.trim();
  if (!name) {
    status.textContent = "Введите название задачи.";
    taskTitle.focus();
    return;
  }
  const chosenUserId = taskAssignee.value ? Number(taskAssignee.value) : null;
  const payload = {
    name,
    description: taskDescription.value.trim() || null,
    priority: Number(taskPriority.value),
    deadline: toUtcIsoOrNull(taskDeadline.value),
    userId: chosenUserId,
    columnId: Number(taskColumn.value),
    tagIds: null,
  };

  setLoading(true);
  try {
    await withApiToken(async (token) => {
      const created = await createTask(snapshot.id, payload, token);
      if (chosenUserId !== null) knownAssignees.set(created.id, chosenUserId);
      taskTitle.value = "";
      taskDescription.value = "";
      taskDeadline.value = "";
      taskPriority.value = "0";
      taskAssignee.value = "";
      showBoard(await getBoard(snapshot.id, token), { forceRender: true });
      status.textContent = `Создана задача: ${created.name}.`;
    });
  } catch (error) {
    handleActionError("Не удалось подтвердить создание задачи.", error);
  } finally {
    setLoading(false);
  }
});

async function refreshBoard() {
  if (!boardChanged || !snapshot || loading || refreshing || draggedId || editingTaskId !== null || editingColumnId !== null) {
    return;
  }
  refreshing = true;
  boardChanged = false;
  const startedAt = operation;
  const boardId = snapshot.id;
  try {
    await withApiToken(async (token) => {
      const next = await getBoard(boardId, token);
      if (operation !== startedAt || draggedId || editingTaskId !== null || editingColumnId !== null || snapshot?.id !== boardId) {
        boardChanged = true;
      } else if (showBoard(next)) {
        status.textContent = "Доска обновлена по сигналу сервера.";
      }
    });
  } catch (error) {
    if (operation === startedAt) handleActionError("Не удалось обновить доску.", error);
  } finally {
    refreshing = false;
    if (boardChanged) void refreshBoard();
  }
}

function connectBoard(boardId) {
  stopRealtime();

  const hub = new signalR.HubConnectionBuilder()
    .withUrl("/hubs/boards", {
      transport: signalR.HttpTransportType.WebSockets,
      accessTokenFactory: () => getValidToken(),
    })
    .build();

  let retryTimer;
  let stopped = false;
  let accessDenied = false;

  connection = hub;
  stopConnectionCleanup = () => {
    stopped = true;
    clearTimeout(retryTimer);
    retryTimer = undefined;
  };

  const invalidate = () => {
    if (stopped || connection !== hub) return;
    boardChanged = true;
    void refreshBoard();
  };

  hub.on("BoardChanged", (changedBoardId) => {
    if (changedBoardId === boardId) invalidate();
  });

  function retry() {
    if (stopped || connection !== hub || retryTimer || accessDenied) return;
    setRealtime("Realtime отключён. Переподключаемся…", "warn");
    retryTimer = setTimeout(() => {
      retryTimer = undefined;
      void join();
    }, 3000);
  }

  async function join() {
    if (stopped || connection !== hub) return;
    setRealtime("Подключаем Realtime…", "warn");
    try {
      await getValidToken();
      if (stopped || connection !== hub) return;
      await hub.start();
      if (stopped || connection !== hub) {
        void hub.stop();
        return;
      }
      await hub.invoke("JoinBoard", boardId);
      if (stopped || connection !== hub) return;
      setRealtime("Realtime подключён", "ok");
      invalidate();
    } catch (error) {
      if (stopped || connection !== hub) return;
      if (error.message?.includes("Board access denied.")) {
        accessDenied = true;
        setRealtime("Realtime недоступен (нет доступа)", "err");
      }
      try {
        await hub.stop();
      } catch {
        // ignore stop errors on failed start
      }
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
