// Перетаскивание карточек мышью.
//
// Как это работает:
//  - события перетаскивания ловятся на document (делегирование), поэтому модуль переживает любые перерисовки Blazor;
//  - DOM, которым управляет Blazor, мы НЕ создаём и НЕ удаляем — только переключаем CSS-классы подсветки;
//  - при отпускании кнопки мыши в .NET уходит ОДИН вызов OnCardDropped(карточка, колонка, индекс);
//    дальше работает тот же серверный MoveCardAsync, что и у кнопок ◀ ▲ ▼ ▶ (права и позиции считает сервер).

let dotNetRef = null;
let dragged = null;   // { cardId, element } — пока идёт перетаскивание

const MARKS = ['tb-dragging', 'tb-drop-before', 'tb-drop-end', 'tb-drop-over'];

function closest(target, selector) {
    if (target instanceof Element) return target.closest(selector);
    return target && target.parentElement ? target.parentElement.closest(selector) : null;
}

function clearMarks() {
    for (const cls of MARKS) {
        document.querySelectorAll('.' + cls).forEach(el => el.classList.remove(cls));
    }
}

function finish() {
    dragged = null;
    clearMarks();
}

// Куда вставить карточку: индекс считается среди карточек колонки БЕЗ перетаскиваемой —
// ровно так его ожидает сервер (BoardService.MoveCardAsync). Порядок в DOM совпадает с порядком по Position.
function dropPosition(column, clientY) {
    const cards = [...column.querySelectorAll('[data-card-id]')].filter(el => el !== (dragged && dragged.element));
    let index = 0;
    for (const card of cards) {
        const rect = card.getBoundingClientRect();
        if (clientY > rect.top + rect.height / 2) index++;
        else break;
    }
    return { index, before: cards[index] || null };
}

function onDragStart(e) {
    const card = closest(e.target, '[data-card-id]');
    if (!card || card.getAttribute('draggable') !== 'true') return;

    dragged = { cardId: Number(card.dataset.cardId), element: card };
    console.log('[dragdrop] dragstart, карточка', dragged.cardId);
    e.dataTransfer.effectAllowed = 'move';
    e.dataTransfer.setData('text/plain', String(dragged.cardId));   // Firefox не начинает перетаскивание без данных
    setTimeout(() => card.classList.add('tb-dragging'), 0);          // после старта, чтобы не сорвать перетаскивание
}

function onDragOver(e) {
    if (!dragged) return;
    const column = closest(e.target, '[data-column-id]');
    if (!column) return;   // между колонками бросить нельзя

    e.preventDefault();    // без этого браузер не разрешит drop
    e.dataTransfer.dropEffect = 'move';

    const { before } = dropPosition(column, e.clientY);
    document.querySelectorAll('.tb-drop-before, .tb-drop-end, .tb-drop-over')
        .forEach(el => el.classList.remove('tb-drop-before', 'tb-drop-end', 'tb-drop-over'));
    column.classList.add('tb-drop-over');
    if (before) before.classList.add('tb-drop-before');   // линия над карточкой, перед которой встанем
    else column.classList.add('tb-drop-end');             // линия внизу колонки
}

function onDrop(e) {
    if (!dragged) return;
    const column = closest(e.target, '[data-column-id]');
    const cardId = dragged.cardId;
    if (!column) { finish(); return; }

    e.preventDefault();
    const columnId = Number(column.dataset.columnId);
    const { index } = dropPosition(column, e.clientY);
    finish();

    console.log('[dragdrop] drop: карточка', cardId, 'колонка', columnId, 'индекс', index);
    if (dotNetRef) {
        dotNetRef.invokeMethodAsync('OnCardDropped', cardId, columnId, index).catch(() => { /* соединение закрыто */ });
    }
}

function onDragEnd() {
    finish();   // отпустили вне колонки или нажали Esc
}

export function init(ref) {
    dispose();
    dotNetRef = ref;
    console.log('[dragdrop] модуль подключён');
    document.addEventListener('dragstart', onDragStart);
    document.addEventListener('dragover', onDragOver);
    document.addEventListener('drop', onDrop);
    document.addEventListener('dragend', onDragEnd);
}

export function dispose() {
    document.removeEventListener('dragstart', onDragStart);
    document.removeEventListener('dragover', onDragOver);
    document.removeEventListener('drop', onDrop);
    document.removeEventListener('dragend', onDragEnd);
    dotNetRef = null;
    finish();
}
