<script setup lang="ts">
import { bridge } from './bridge'
import { computed, nextTick, onMounted, onUnmounted, ref } from 'vue'

import ExplorerIcon from './ExplorerIcon.vue'

const props = defineProps<{ map?: boolean }>()
interface Column { name: string; width: number }
interface AssetRow { cells: string[]; selected: boolean }
interface AssetListState {
  type: 'assetList'
  revision: number
  count: number
  columns: Column[]
  search: string
  sort: number
  reverse: boolean
}
interface AssetRows { type: 'assetRows'; revision: number; start: number; rows: AssetRow[] }

const viewport = ref<HTMLDivElement>()
const searchBox = ref<HTMLInputElement>()
const columns = ref<Column[]>([])
const rows = ref<AssetRow[]>([])
const total = ref(0)
const search = ref('')
const sort = ref(-1)
const reverse = ref(false)
const focused = ref(-1)
const pageStart = ref(0)
const rowHeight = 23
const headerHeight = 24
// Chromium caps the height of a single element. Compress the scrollbar for very large lists.
const trackHeight = computed(() => Math.min(16_000_000, total.value * rowHeight))
const track = computed(() => columns.value.map(c => c.width + 'px').join(' '))
let revision = -1
let wantedStart = -1
let wantedLength = 0
let frame = 0
let observer: ResizeObserver | undefined
const pageTop = ref(0)

function post(type: string, args: Record<string, unknown> = {}) {
  bridge?.postMessage({ type, revision, ...args })
}

function visibleHeight() {
  return Math.max(rowHeight, (viewport.value?.clientHeight ?? 0) - headerHeight)
}

function scrollScale() {
  return Math.max(1, (total.value * rowHeight - visibleHeight()) / Math.max(1, trackHeight.value - visibleHeight()))
}

function updatePage(force = false) {
  if (!viewport.value || revision < 0) return
  const top = viewport.value.scrollTop
  const logicalTop = top * scrollScale()
  const first = Math.min(total.value, Math.max(0, Math.floor(logicalTop / rowHeight) - 5))
  const length = Math.min(512, total.value - first, Math.ceil(visibleHeight() / rowHeight) + 12)
  if (!force && wantedStart === first && wantedLength === length) return
  wantedStart = first
  wantedLength = length
  post('assetRows', { start: first, length })
}

function schedulePage() {
  if (!frame) frame = requestAnimationFrame(() => {
    frame = 0
    updatePage()
  })
}

function receive(event: MessageEvent<unknown>) {
  const data = event.data as AssetListState | AssetRows | { type: 'assetFocusSearch' } | null
  if (data?.type === 'assetList') {
    revision = data.revision
    if (columns.value.length !== data.columns.length)
      columns.value = data.columns.map(c => ({ ...c, width: Math.max(50, c.width) }))
    total.value = data.count
    search.value = data.search
    sort.value = data.sort
    reverse.value = data.reverse
    rows.value = []
    focused.value = -1
    if (viewport.value) viewport.value.scrollTop = 0
    nextTick(() => updatePage(true))
  } else if (data?.type === 'assetRows' && data.revision === revision && data.start === wantedStart) {
    rows.value = data.rows
    pageStart.value = data.start
    const top = viewport.value?.scrollTop ?? 0
    pageTop.value = top + data.start * rowHeight - top * scrollScale()
  } else if (data?.type === 'assetFocusSearch') {
    searchBox.value?.focus()
  }
}

function query(event: Event) {
  search.value = (event.target as HTMLInputElement).value
  post('assetQuery', { text: search.value })
}

function select(index: number, extend: boolean, toggle: boolean) {
  focused.value = index
  post('assetSelect', { index, extend, toggle })
  updatePage(true)
}

function clickRow(index: number, event: MouseEvent) {
  viewport.value?.focus({ preventScroll: true })
  select(index, event.shiftKey, event.ctrlKey || event.metaKey)
}

function context(index: number, column: number, x: number, y: number) {
  focused.value = index
  post('assetContext', { index, column, x: Math.round(x), y: Math.round(y) })
  updatePage(true)
}

function keyDown(event: KeyboardEvent) {
  if (!viewport.value || event.target !== viewport.value) return
  const page = Math.max(1, Math.floor(visibleHeight() / rowHeight))
  const current = focused.value
  let index: number
  if (props.map && event.ctrlKey && /^(a|c)$/i.test(event.key)) {
    event.preventDefault()
    post(event.key.toLowerCase() === 'a' ? 'assetSelectAll' : 'assetCopy')
    updatePage(true)
    return
  }
  if (!props.map && event.ctrlKey && /^[abgnrsw]$/i.test(event.key)) {
    event.preventDefault()
    post('assetPreviewKey', { key: event.key.toUpperCase().charCodeAt(0) })
    return
  }
  if (total.value === 0) return
  switch (event.key) {
    case 'ArrowDown': index = current + 1; break
    case 'ArrowUp': index = current - 1; break
    case 'PageDown': index = current + page; break
    case 'PageUp': index = current - page; break
    case 'Home': index = 0; break
    case 'End': index = total.value - 1; break
    case ' ': index = Math.max(0, current); break
    case 'ContextMenu':
    case 'F10': {
      if ((event.key === 'F10' && !event.shiftKey) || current < 0) return
      event.preventDefault()
      const cell = document.getElementById('asset-' + current)?.getBoundingClientRect()
      if (cell) context(current, 0, cell.left + 8, cell.bottom)
      return
    }
    default: return
  }
  event.preventDefault()
  index = Math.min(total.value - 1, Math.max(0, index))
  const scale = scrollScale()
  const top = index * rowHeight
  const currentTop = viewport.value.scrollTop * scale
  if (top < currentTop) viewport.value.scrollTop = top / scale
  else if (top + rowHeight > currentTop + visibleHeight())
    viewport.value.scrollTop = (top + rowHeight - visibleHeight()) / scale
  if (event.ctrlKey && event.key !== ' ' && !event.shiftKey) {
    focused.value = index
    updatePage()
  } else select(index, event.shiftKey, event.ctrlKey)
}

function resizeColumn(event: PointerEvent, column: Column) {
  const handle = event.currentTarget as HTMLElement
  const initial = column.width
  const origin = event.clientX
  handle.setPointerCapture(event.pointerId)
  function move(e: PointerEvent) { column.width = Math.max(42, initial + e.clientX - origin) }
  function end() {
    handle.removeEventListener('pointermove', move)
    handle.removeEventListener('lostpointercapture', end)
  }
  handle.addEventListener('pointermove', move)
  handle.addEventListener('lostpointercapture', end)
}

function drop(event: DragEvent) {
  const files = Array.from(event.dataTransfer?.files ?? [])
  if (!props.map && files.length) bridge?.postMessageWithAdditionalObjects?.({ type: 'assetDrop' }, files)
}

onMounted(() => {
  bridge?.addEventListener('message', receive)
  observer = new ResizeObserver(schedulePage)
  if (viewport.value) observer.observe(viewport.value)
  post('assetReady')
})
onUnmounted(() => {
  bridge?.removeEventListener('message', receive)
  observer?.disconnect()
  cancelAnimationFrame(frame)
})
</script>

<template>
  <main class="assets" @dragover.prevent @drop.prevent="drop">
    <form v-if="!map" role="search" @submit.prevent="post('assetSearch')">
      <ExplorerIcon type="Search" />
      <input ref="searchBox" type="search" :value="search" placeholder="Search assets" aria-label="Search assets"
        title="Search name, container or PathID with a regular expression. Press Enter to apply." @input="query">
      <span class="count" :title="total.toLocaleString() + ' assets'">{{ total.toLocaleString() }}</span>
    </form>
    <div ref="viewport" class="viewport" tabindex="0" role="grid" :aria-label="map ? 'Asset map entries' : 'Asset List'" aria-multiselectable="true"
      :aria-rowcount="total + 1" :aria-colcount="columns.length" :aria-activedescendant="focused >= 0 ? 'asset-' + focused : undefined"
      @scroll="schedulePage" @keydown="keyDown" @contextmenu.prevent>
      <div class="sheet" :style="{ '--track': track }">
        <div class="header" role="row" aria-rowindex="1">
          <div v-for="(column, i) in columns" :key="column.name" role="columnheader" class="heading"
            :aria-sort="sort === i ? (reverse ? 'descending' : 'ascending') : 'none'">
            <button type="button" @click="post('assetSort', { column: i })">{{ column.name }}<span v-if="sort === i" aria-hidden="true">{{ reverse ? ' ↓' : ' ↑' }}</span></button>
            <span class="resize" @pointerdown.prevent="resizeColumn($event, column)" />
          </div>
        </div>
        <div class="body" role="rowgroup" :style="{ height: trackHeight + 'px' }">
          <div class="page" :style="{ transform: 'translateY(' + pageTop + 'px)' }">
            <div v-for="(row, offset) in rows" :id="'asset-' + (pageStart + offset)" :key="pageStart + offset" class="row" role="row"
              :aria-rowindex="pageStart + offset + 2" :aria-selected="row.selected" :class="{ focused: focused === pageStart + offset }"
              @click="clickRow(pageStart + offset, $event)">
              <div v-for="(cell, i) in row.cells" :key="i" class="cell" role="gridcell" :title="cell"
                @contextmenu.prevent.stop="context(pageStart + offset, i, $event.clientX, $event.clientY)"><ExplorerIcon v-if="i === 0 && !map" :type="row.cells[2] ?? ''" /><span>{{ cell }}</span></div>
            </div>
          </div>
        </div>
      </div>
      <p v-if="columns.length && !total" class="empty">{{ search ? 'No matching assets' : 'No assets loaded' }}</p>
    </div>
  </main>
</template>

<style scoped>
:global(body) { margin: 0; }
.assets { display: flex; flex-flow: column; height: 100dvh; overflow: hidden; color: var(--studio-text); background: var(--studio-panel); font: 12px/1.35 "Segoe UI", sans-serif; user-select: none; }
form { display: flex; position: relative; align-items: center; flex: none; gap: 8px; padding: 6px 8px; }
form svg { position: absolute; left: 14px; top: 12px; width: 13px; height: 13px; pointer-events: none; }
input { width: 0; flex: 1; height: 25px; box-sizing: border-box; padding: 2px 6px 2px 25px; border: 1px solid var(--studio-line); border-radius: 3px; font: inherit; color: inherit; background: var(--studio-bg); }
input::placeholder { color: var(--studio-muted); }
input:focus-visible { outline: 1px solid var(--studio-accent); outline-offset: -1px; }
.count { color: var(--studio-muted); font-variant-numeric: tabular-nums; }
.viewport { position: relative; flex: 1; min-height: 0; overflow: auto; outline: none; }
.sheet { width: max-content; min-width: 100%; }
.header, .row { display: grid; grid-template-columns: var(--track); }
.header { position: sticky; top: 0; z-index: 1; height: 24px; box-sizing: border-box; border-block: 1px solid var(--studio-line); background: var(--studio-raised); color: var(--studio-muted); }
.heading { position: relative; min-width: 0; }
.heading button { width: 100%; height: 100%; text-align: left; padding: 0 8px; background: transparent; color: inherit; border: 0; font: inherit; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.heading button:hover, .row:hover { background: var(--studio-raised); color: var(--studio-text); }
.resize { position: absolute; top: 0; right: 0; height: 100%; width: 5px; cursor: col-resize; touch-action: none; border-right: 1px solid var(--studio-line); }
.body { position: relative; overflow: hidden; }
.page { position: absolute; inset: 0 0 auto; }
.row { height: 23px; }
.row[aria-selected="true"] { background: var(--studio-selected); }
.viewport:focus-visible .row.focused { outline: 1px solid var(--studio-accent); outline-offset: -1px; }
.cell { display: flex; align-items: center; gap: 7px; min-width: 0; padding: 0 8px; }
.cell span { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.empty { position: sticky; left: 0; width: fit-content; margin: 12px 10px; color: var(--studio-muted); }
</style>
