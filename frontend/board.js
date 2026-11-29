import { createTask, getBoard, moveTask, openDemoSession, prepareBoard } from "./api.js";

const board = document.querySelector("#board");
const status = document.querySelector("#status");
const createProject = document.querySelector("#create-project");
const demoUser = document.querySelector("#demo-user");
const identity = document.querySelector("#identity");
const taskForm = document.querySelector("#create-task");
const taskColumn = taskForm.elements.namedItem("column");
const taskTitle = taskForm.elements.namedItem("title");
const createTaskButton = taskForm.querySelector("button");
let activeSlot = sessionStorage.getItem("kaban.demo-user") === "2" ? "2" : "1";
let session;
let snapshot;
let loading = false;
let polling = false;
let operation = 0;
let draggedId = null;
let dropTarget = null;

function setLoading(value) {
  loading = value;
  if (value) operation++;
  demoUser.disabled = value;
  createProject.disabled = value || !session;
  createTaskButton.disabled = value || !session || !snapshot?.columns.length;
}

function showBoard(next) {
  if (JSON.stringify(snapshot) === JSON.stringify(next)) return false;
  snapshot = next;
  document.querySelector("h1").textContent = next.name;
  render();
  return true;
}

async function moveCard(id, columnId, anchorId = null, after = false) {
  if (loading || id === anchorId) return;
  setLoading(true);
  try {
    const columns = snapshot.columns;
    const destination = columns.find((column) => column.id === Number(columnId));
    const tasks = sortedTasks(destination).filter((task) => task.id !== Number(id));
    const anchorIndex = tasks.findIndex((task) => task.id === Number(anchorId));
    const index = anchorIndex < 0 ? tasks.length : anchorIndex + Number(after);
    const result = await moveTask(id, {
      columnId: destination.id,
      prevTaskId: tasks[index - 1]?.id ?? null,
      nextTaskId: tasks[index]?.id ?? null,
    }, session.token);
    showBoard(await getBoard(snapshot.id, session.token));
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
});

async function openBoard(createNew = false, slot = activeSlot) {
  if (loading) return;
  setLoading(true);
  try {
    const url = new URL(location.href);
    const boardId = url.searchParams.get("board");
    const nextSession = await openDemoSession(slot);
    const next = !createNew && /^[1-9]\d*$/.test(boardId)
      ? await getBoard(boardId, nextSession.token)
      : await prepareBoard(nextSession, createNew);
    session = nextSession;
    activeSlot = slot;
    sessionStorage.setItem("kaban.demo-user", slot);
    identity.textContent = `Пользователь ${slot} (ID ${session.userId}) · ${session.teamName} (ID ${session.teamId})`;
    showBoard(next);
    url.searchParams.set("board", next.id);
    history.replaceState(null, "", url);
    status.textContent = "Доска подключена к API. Данные обновляются каждые 2 секунды.";
  } catch (error) {
    status.textContent = `Не удалось открыть доску. ${error.message}`;
  } finally {
    demoUser.value = activeSlot;
    setLoading(false);
  }
}

createProject.addEventListener("click", () => void openBoard(true));
demoUser.addEventListener("change", () => void openBoard(false, demoUser.value));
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
    await createTask(snapshot.id, name, Number(taskColumn.value), session.token);
    taskTitle.value = "";
    status.textContent = `Создана задача: ${name}.`;
    showBoard(await getBoard(snapshot.id, session.token));
  } catch (error) {
    status.textContent = `Не удалось подтвердить создание задачи. ${error.message}`;
  } finally {
    setLoading(false);
  }
});
void openBoard();

setInterval(async () => {
  if (!snapshot || loading || polling || draggedId) return;
  polling = true;
  const startedAt = operation;
  try {
    const next = await getBoard(snapshot.id, session.token);
    if (operation === startedAt && !draggedId && showBoard(next)) {
      status.textContent = "Получены изменения из API.";
    }
  } catch (error) {
    if (operation === startedAt) status.textContent = `Не удалось обновить доску. ${error.message}`;
  } finally {
    polling = false;
  }
}, 2000);
