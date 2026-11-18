<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref } from 'vue'
import { bridge } from './bridge'
import AssetList from './AssetList.vue'
import ExplorerIcon from './ExplorerIcon.vue'
import StudioIcon from './StudioIcon.vue'

interface MapFile { name: string; path: string; count: number }
interface Query { text: string; fields: string[]; regex: boolean; types: string[] }
interface Controls {
  type: 'mapControls'
  main: MapFile | null
  other: MapFile | null
  types: { id: string; label: string }[]
  compare: number
  counts: number[]
  results: number
  busy: boolean
  updating: boolean
  notice: string
  noticeError: boolean
  queryError: string
  query: Query
}
interface Selection {
  type: 'mapSelection'
  count: number
  detail: {
    cells: string[]
    typeLabel: string
    compared: { hash: string | null; source: string | null } | null
  } | null
}

const searchFields = ['名称', '容器路径', '源文件', '路径 ID', 'SHA-256 哈希']
const comparisonLabels = ['主映射全部', '仅主映射', '仅对比映射', '内容不同']
const detailFields = [
  { column: 1, label: '容器路径' },
  { column: 2, label: '源文件' },
  { column: 3, label: '路径 ID' },
  { column: 5, label: 'SHA-256 哈希' },
]
const emptyQuery = (): Query => ({ text: '', fields: searchFields.map(() => ''), regex: false, types: [] })
const format = (count: number) => count.toLocaleString('zh-CN')
const controls = ref<Controls>()
const selection = ref<Selection>({ type: 'mapSelection', count: 0, detail: null })
const query = ref(emptyQuery())
const searchBox = ref<HTMLInputElement>()
const welcomeButton = ref<HTMLButtonElement>()
const root = ref<HTMLElement>()
const filtersOpen = ref(false)
const popover = ref<'types' | 'manage'>()
const dropSlot = ref<'main' | 'other'>()
const pending = ref(false)
let searchTimer: ReturnType<typeof setTimeout> | undefined
let focusOnReady = true

const busy = computed(() => !controls.value || controls.value.busy)
const blocked = computed(() => busy.value || controls.value?.updating || pending.value)
const advancedCount = computed(() => query.value.fields.filter(text => text.trim()).length + Number(query.value.regex))
const hasFilters = computed(() => !!(query.value.text.trim() || advancedCount.value || query.value.types.length))
const emptyResults = computed(() => {
  if (blocked.value) return ''
  if (controls.value?.queryError) return '请修改搜索条件后重试。'
  if (hasFilters.value) return '没有匹配的条目。可以清除筛选或缩短搜索词。'
  return controls.value?.compare ? '此比较分组没有条目。' : '这份映射没有资源条目。'
})
const notice = computed(() => controls.value?.queryError || controls.value?.notice || '')

function command(id: string) {
  popover.value = undefined
  bridge?.postMessage({ type: 'mapCommand', id })
}

function applySearch() {
  clearTimeout(searchTimer)
  pending.value = false
  bridge?.postMessage({ type: 'mapFilter', ...query.value })
}

function queueSearch() {
  if (busy.value) return
  clearTimeout(searchTimer)
  pending.value = true
  searchTimer = setTimeout(applySearch, 180)
}

function clearFilters() {
  query.value = emptyQuery()
  applySearch()
  searchBox.value?.focus()
}

function chooseType(type?: string) {
  query.value.types = type === undefined ? [] : query.value.types.includes(type)
    ? query.value.types.filter(value => value !== type) : [...query.value.types, type]
  applySearch()
}

function chooseComparison(index: number) {
  if (pending.value) applySearch()
  bridge?.postMessage({ type: 'mapCompare', index })
}

function copyField(column: number, compare = false) {
  bridge?.postMessage({ type: 'mapCopyField', column, compare })
}

function receive(event: MessageEvent<unknown>) {
  const data = event.data as Controls | Selection | undefined
  if (data?.type === 'mapControls') {
    if (!!data.main !== !!controls.value?.main) focusOnReady = true
    if (!controls.value || (!data.main && controls.value.main)) {
      query.value = { ...data.query, fields: searchFields.map((_, index) => data.query.fields[index] ?? '') }
      if (!data.main) {
        clearTimeout(searchTimer)
        pending.value = false
        filtersOpen.value = false
      }
    } else if (data.busy && pending.value) {
      clearTimeout(searchTimer)
    }
    const resumeSearch = pending.value && controls.value?.busy && !data.busy
    controls.value = data
    if (resumeSearch) queueSearch()
    if (focusOnReady && !data.busy) {
      focusOnReady = false
      nextTick(() => (searchBox.value ?? welcomeButton.value)?.focus())
    }
  } else if (data?.type === 'mapSelection') {
    selection.value = data
  }
}

function togglePopover(name: 'types' | 'manage') {
  popover.value = popover.value === name ? undefined : name
  if (popover.value) nextTick(() => root.value?.querySelector<HTMLElement>('.popover button:enabled, .popover input:enabled')?.focus())
}

function outside(event: PointerEvent) {
  if (popover.value && !(event.target as Element | null)?.closest('[data-map-popover]')) popover.value = undefined
}

function keyboard(event: KeyboardEvent) {
  if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'f' && searchBox.value) {
    event.preventDefault()
    searchBox.value.focus()
    searchBox.value.select()
  } else if (event.key === 'Escape') {
    event.preventDefault()
    if (popover.value) {
      root.value?.querySelector<HTMLElement>('[data-map-popover] > [aria-expanded="true"]')?.focus()
      popover.value = undefined
    } else command('close')
  }
}

function slotAt(event: DragEvent) {
  const target = (event.target as Element | null)?.closest<HTMLElement>('[data-drop]')
  if (!controls.value?.main || target?.dataset.drop === 'main') return 'main'
  if (target?.dataset.drop === 'other') return 'other'
}

function dragOver(event: DragEvent) {
  if (busy.value || !event.dataTransfer?.types.includes('Files')) return
  dropSlot.value = slotAt(event)
  event.dataTransfer.dropEffect = dropSlot.value ? 'copy' : 'none'
}

function dragLeave(event: DragEvent) {
  if (!root.value?.contains(event.relatedTarget as Node | null)) dropSlot.value = undefined
}

function drop(event: DragEvent) {
  const files = Array.from(event.dataTransfer?.files ?? [])
  const target = slotAt(event)
  dropSlot.value = undefined
  if (target && files.length && !busy.value) bridge?.postMessageWithAdditionalObjects?.({ type: 'mapDrop', compare: target === 'other' }, files)
}

onMounted(() => {
  bridge?.addEventListener('message', receive)
  window.addEventListener('keydown', keyboard)
  window.addEventListener('pointerdown', outside)
  bridge?.postMessage({ type: 'mapReady' })
})
onUnmounted(() => {
  bridge?.removeEventListener('message', receive)
  window.removeEventListener('keydown', keyboard)
  window.removeEventListener('pointerdown', outside)
  clearTimeout(searchTimer)
})
</script>

<template>
  <div ref="root" class="map-browser" @dragover.prevent="dragOver" @dragleave="dragLeave" @drop.prevent="drop">
    <div v-if="!controls?.main" class="welcome" :class="{ 'drop-active': dropSlot }">
      <StudioIcon name="stack" />
      <h1>打开资源映射</h1>
      <p>浏览 AssetMap 中的资源，或打开两份映射比较版本差异。</p>
      <button ref="welcomeButton" class="primary" type="button" :disabled="busy" @click="command('openMain')">
        <StudioIcon name="folder" /> 选择映射文件
      </button>
      <small>可拖入一份或两份 .map 或 .json 文件</small>
      <p v-if="notice" class="notice" :class="{ error: controls?.noticeError }" role="status">{{ notice }}</p>
    </div>

    <template v-else>
      <div class="map-files">
        <section class="file-slot" data-drop="main" :class="{ 'drop-active': dropSlot === 'main' }" aria-label="主映射">
          <StudioIcon name="file" />
          <div class="file-info">
            <small>主映射 <span>· {{ format(controls.main.count) }} 条</span></small>
            <strong :title="controls.main.path">{{ controls.main.name }}</strong>
          </div>
          <button type="button" :disabled="busy" aria-label="更换主映射" @click="command('openMain')">更换</button>
        </section>
        <section class="file-slot" data-drop="other" :class="{ 'drop-active': dropSlot === 'other', vacant: !controls.other }" aria-label="对比映射">
          <StudioIcon name="stack" />
          <div class="file-info">
            <small>对比映射 <span v-if="controls.other">· {{ format(controls.other.count) }} 条</span></small>
            <strong v-if="controls.other" :title="controls.other.path">{{ controls.other.name }}</strong>
            <span v-else>添加一份映射以查看差异</span>
          </div>
          <button type="button" :disabled="busy" :aria-label="controls.other ? '更换对比映射' : '添加对比映射'" @click="command('openOther')">
            {{ controls.other ? '更换' : '添加' }}
          </button>
          <button v-if="controls.other" type="button" class="icon-button" :disabled="busy" aria-label="移除对比映射" @click="command('clearOther')">×</button>
        </section>
        <div class="popover-host manage" data-map-popover>
          <button type="button" :disabled="busy" :aria-expanded="popover === 'manage'" aria-controls="map-manage" @click="togglePopover('manage')">
            管理映射 <span aria-hidden="true">⌄</span>
          </button>
          <div v-if="popover === 'manage'" id="map-manage" class="popover">
            <button type="button" :disabled="blocked || !controls.results" @click="command('relocateSource')">重新定位当前结果的源文件</button>
            <button type="button" @click="command('clearMain')">关闭全部映射</button>
          </div>
        </div>
      </div>

      <div v-if="controls.other" class="comparison" role="group" aria-label="比较结果">
        <button v-for="(label, index) in comparisonLabels" :key="label" type="button" :disabled="busy"
          :aria-pressed="controls.compare === index" @click="chooseComparison(index)">
          {{ label }} <span>{{ format(controls.counts[index] ?? 0) }}</span>
        </button>
      </div>

      <form class="map-search" role="search" @submit.prevent="applySearch">
        <div class="search-input">
          <ExplorerIcon type="Search" />
          <input ref="searchBox" v-model="query.text" type="search" :disabled="busy"
            aria-label="搜索映射条目" placeholder="搜索名称、容器路径、源文件、路径 ID 或哈希"
            @input="!($event as InputEvent).isComposing && queueSearch()" @compositionend="queueSearch()">
          <kbd aria-hidden="true">Ctrl+F</kbd>
        </div>
        <div class="popover-host type-filter" data-map-popover>
          <button type="button" :disabled="busy || !controls.types.length" :aria-expanded="popover === 'types'" aria-controls="map-types" @click="togglePopover('types')">
            {{ query.types.length ? '资源类型 · ' + query.types.length : '全部类型' }} <span aria-hidden="true">⌄</span>
          </button>
          <div v-if="popover === 'types'" id="map-types" class="popover">
            <button type="button" :aria-pressed="!query.types.length" @click="chooseType()">全部类型</button>
            <div class="type-options">
              <label v-for="type in controls.types" :key="type.id">
                <input type="checkbox" :checked="query.types.includes(type.id)" @change="chooseType(type.id)">
                {{ type.label }}
              </label>
            </div>
          </div>
        </div>
        <button type="button" :disabled="busy" :aria-expanded="filtersOpen" aria-controls="map-advanced" @click="filtersOpen = !filtersOpen">
          高级筛选<span v-if="advancedCount"> · {{ advancedCount }}</span>
        </button>
        <button v-if="hasFilters" class="quiet" type="button" :disabled="busy" @click="clearFilters">清除筛选</button>
      </form>

      <section v-if="filtersOpen" id="map-advanced" class="advanced" aria-label="高级筛选">
        <label v-for="(label, index) in searchFields" :key="label">
          {{ label }}
          <input v-model="query.fields[index]" :disabled="busy"
            @input="!($event as InputEvent).isComposing && queueSearch()" @compositionend="queueSearch()" @keydown.enter.prevent="applySearch">
        </label>
        <label class="regex">
          <input v-model="query.regex" type="checkbox" :disabled="busy" @change="applySearch"> 使用正则表达式
        </label>
      </section>

      <section class="map-workspace" :class="{ 'has-selection': selection.count > 0 }" aria-label="映射条目与详情">
        <div class="map-results" :aria-busy="!!(controls.updating || pending)">
          <div class="result-meta">
            <span>{{ format(controls.results) }} 条结果</span>
            <span v-if="controls.updating || pending" class="working">正在筛选…</span>
          </div>
          <AssetList map class="entries" :empty-message="emptyResults" :blocked="blocked" :selected-count="selection.count" />
        </div>
        <aside class="detail" aria-label="条目详情">
          <div class="detail-heading"><StudioIcon name="browser" /> 条目详情</div>
          <div v-if="selection.detail" class="detail-content">
            <h2>{{ selection.detail.cells[0] || '未命名资源' }}</h2>
            <div class="resource-type"><ExplorerIcon :type="selection.detail.cells[4] ?? ''" /> {{ selection.detail.typeLabel }}</div>
            <dl>
              <div v-for="field in detailFields" :key="field.column" class="detail-field">
                <dt>{{ field.label }}<span v-if="selection.detail.compared && (field.column === 5 || field.column === 2 && selection.detail.compared.source !== selection.detail.cells[2])">（主映射）</span></dt>
                <dd>
                  <span>{{ selection.detail.cells[field.column] || '—' }}</span>
                  <button v-if="selection.detail.cells[field.column]" type="button" class="quiet" :disabled="blocked"
                    :aria-label="'复制' + field.label" @click="copyField(field.column)">复制</button>
                </dd>
              </div>
              <div v-if="selection.detail.compared" class="detail-field difference">
                <dt>SHA-256 哈希（对比映射）</dt>
                <dd>
                  <span>{{ selection.detail.compared.hash || '—' }}</span>
                  <button v-if="selection.detail.compared.hash" type="button" class="quiet" :disabled="blocked"
                    aria-label="复制对比映射的哈希" @click="copyField(5, true)">复制</button>
                </dd>
              </div>
              <div v-if="selection.detail.compared?.source && selection.detail.compared.source !== selection.detail.cells[2]" class="detail-field">
                <dt>源文件（对比映射）</dt>
                <dd>
                  <span>{{ selection.detail.compared.source }}</span>
                  <button type="button" class="quiet" :disabled="blocked"
                    aria-label="复制对比映射的源文件路径" @click="copyField(2, true)">复制</button>
                </dd>
              </div>
            </dl>
          </div>
          <p v-else class="detail-empty">{{ selection.count > 1 ? '选中单条资源可查看其完整信息。' : '选中条目可查看完整路径、路径 ID 和哈希。' }}</p>
        </aside>
      </section>

      <div class="map-footer">
        <div class="footer-status">
          <span class="selected-count">已选 {{ format(selection.count) }} 条</span>
          <span v-if="notice" class="notice" :class="{ error: controls.noticeError || controls.queryError }" role="status">{{ notice }}</span>
        </div>
        <div class="selection-actions" role="group" aria-label="选中项操作">
          <button type="button" :disabled="blocked || !selection.count" @click="command('copySelection')">复制所选</button>
          <button type="button" :disabled="blocked || !selection.count" @click="command('exportSelected')"><StudioIcon name="export" /> 导出所选</button>
          <button type="button" class="primary" :disabled="blocked || !selection.count" @click="command('loadSelected')">加载到工作台</button>
        </div>
      </div>
    </template>
  </div>
</template>

<style scoped src="./map-browser.css"></style>
