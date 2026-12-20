<script setup lang="ts">
import { bridge } from './bridge'
import { computed, nextTick, onMounted, onUnmounted, ref } from 'vue'
import WebChrome from './WebChrome.vue'
import StudioIcon from './StudioIcon.vue'
import './menu.css'

interface MenuItem {
  id: string
  label: string
  kind: 'action' | 'menu' | 'heading' | 'separator' | 'select' | 'text'
  enabled: boolean
  checked: boolean
  checkable: boolean
  title?: string
  children?: MenuItem[]
  options?: string[]
  value?: string
  editable?: boolean
}

const menus = ref<MenuItem[]>([])
const path = ref<string[]>([])
const panels = new Map<number, HTMLElement>()
const positions = ref<Record<number, { left: number; top: number }>>({})
const toolbar = ref<HTMLElement>()
const draft = ref<{ id: string, value: string }>()
let hoverTimer = 0
const activePreview = ref(0)
const activeExplorer = ref(0)
const explorerWidth = ref(355)
const propertiesHeight = ref(250)
const workspace = ref<HTMLElement>()
const status = ref('就绪')
const progress = ref(0)
const busy = ref(false)
const dialogView = ref('')
const dialog = ref<HTMLDialogElement>()
const dialogNames: Record<string, string> = {
  about: '关于 HarukaStudio', map: '资源映射浏览器', 'export-options': '导出选项'
}
const context = ref<{ x: number; y: number; items: MenuItem[] }>()
const trail = computed(() => {
  let siblings = menus.value
  const result: MenuItem[] = []
  for (const id of path.value) {
    const item = siblings.find(node => node.id === id)
    if (!item || !item.enabled || item.kind !== 'menu') break
    result.push(item)
    siblings = item.children ?? []
  }
  return result
})
const current = computed(() => trail.value.at(-1))
const ribbonGroups = [
  { label: '加载', actions: [
    { id: 'loadFileToolStripMenuItem', icon: 'file', label: '文件' },
    { id: 'loadFolderToolStripMenuItem', icon: 'folder', label: '文件夹' }
  ] },
  { label: '映射', actions: [
    { id: 'assetBrowserToolStripMenuItem', icon: 'browser', label: '映射浏览' }
  ] },
  { label: '导出', actions: [
    { id: 'exportSelectedAssetsMenuItem', icon: 'export', label: '所选资源' },
    { id: 'exportAllAssetsMenuItem', icon: 'stack', label: '全部资源' },
    { id: 'showExpOpt', icon: 'settings', label: '选项' }
  ] }
] as const

// Use the same command IDs and availability as the full menu, including disabled parents.
const commandItems = computed(() => {
  const items = new Map<string, MenuItem>()
  function collect(nodes: MenuItem[], enabled: boolean) {
    for (const node of nodes) {
      items.set(node.id, enabled ? node : { ...node, enabled: false })
      if (node.children?.length) collect(node.children, enabled && node.enabled)
    }
  }
  collect(menus.value, true)
  return items
})

function runCommand(id: string) {
  const item = commandItems.value.get(id)
  if (item) activate(item)
}

function receive({ data }: MessageEvent) {
  if (data?.type === 'chrome') {
    activePreview.value = data.previewTab
    activeExplorer.value = data.resourceTab
    return
  }
  if (data?.type === 'status') {
    status.value = data.text
    progress.value = data.progress
    busy.value = data.busy
    return
  }
  if (data?.type === 'dialog') {
    dialogView.value = data.view
    if (data.view) nextTick(() => { if (!dialog.value?.open) dialog.value?.showModal() })
    else dialog.value?.close()
    return
  }
  if (data?.type === 'context') {
    context.value = { x: Math.max(4, Math.min(data.x, innerWidth - 245)),
      y: Math.max(4, Math.min(data.y, innerHeight - data.items.length * 28 - 12)), items: data.items }
    nextTick(() => document.querySelector<HTMLButtonElement>('.context-popup button:enabled')?.focus())
    return
  }
  if (data?.type === 'focusMenu') {
    focusMenu()
    return
  }
  if (!data || data.type !== 'menus' || !Array.isArray(data.menus)) return
  menus.value = data.menus
  if (path.value.length && !current.value) closeMenu()
  else if (trail.value.length) nextTick(positionPanels)
}

function resizePane(event: PointerEvent, axis: 'x' | 'y') {
  const handle = event.currentTarget as HTMLElement
  const client = axis === 'x' ? event.clientX : event.clientY
  const size = axis === 'x' ? explorerWidth : propertiesHeight
  const initial = size.value
  handle.setPointerCapture(event.pointerId)
  function move(e: PointerEvent) { setPaneSize(axis, initial + client - (axis === 'x' ? e.clientX : e.clientY)) }
  function end() { handle.removeEventListener('pointermove', move) }
  handle.addEventListener('pointermove', move)
  handle.addEventListener('lostpointercapture', end, { once: true })
}

function setPaneSize(axis: 'x' | 'y', value: number) {
  if (!workspace.value) return
  if (axis === 'x') explorerWidth.value = Math.max(235, Math.min(value, workspace.value.clientWidth - 230))
  else propertiesHeight.value = Math.max(96, Math.min(value, workspace.value.clientHeight - 100))
}

function resizeKey(event: KeyboardEvent, axis: 'x' | 'y') {
  const direction = axis === 'x' ? ['ArrowRight', 'ArrowLeft'] : ['ArrowDown', 'ArrowUp']
  const index = direction.indexOf(event.key)
  if (index < 0) return
  event.preventDefault()
  setPaneSize(axis, (axis === 'x' ? explorerWidth.value : propertiesHeight.value) + (index ? 16 : -16))
}

function rootButton(id: string) {
  return toolbar.value?.querySelector<HTMLButtonElement>(`[data-menu-id="${CSS.escape(id)}"]`)
}

function setPanelRef(level: number, el: unknown) {
  if (el instanceof HTMLElement) panels.set(level, el)
  else panels.delete(level)
}

function clearHoverTimer() {
  if (hoverTimer) {
    window.clearTimeout(hoverTimer)
    hoverTimer = 0
  }
}

function positionPanels() {
  const next: Record<number, { left: number; top: number }> = {}
  const list = trail.value
  for (let level = 0; level < list.length; level++) {
    const el = panels.get(level)
    const width = el?.offsetWidth || 260
    const height = el?.offsetHeight || 160
    if (level === 0) {
      const anchor = rootButton(list[0].id)?.getBoundingClientRect().left ?? 0
      next[0] = { left: Math.max(2, Math.min(anchor, innerWidth - width - 2)), top: 27 }
      continue
    }
    const parentEl = panels.get(level - 1)
    const parentPos = next[level - 1]
    const parentWidth = parentEl?.offsetWidth || 260
    const parentLeft = parentPos?.left ?? parentEl?.getBoundingClientRect().left ?? 0
    const parentRight = parentLeft + parentWidth
    const trigger = parentEl?.querySelector<HTMLElement>(`[data-menu-id="${CSS.escape(list[level].id)}"]`)
    const triggerTop = trigger
      ? (parentPos?.top ?? 27) + trigger.offsetTop - (parentEl?.scrollTop ?? 0)
      : (parentPos?.top ?? 27)
    let x = parentRight - 2
    if (x + width > innerWidth - 4)
      x = Math.max(2, parentLeft - width + 2)
    const y = Math.max(27, Math.min(triggerTop - 4, innerHeight - height - 4))
    next[level] = { left: x, top: y }
  }
  positions.value = next
}

function controls(level: number) {
  return Array.from(panels.get(level)?.querySelectorAll<HTMLElement>(
    '.menu-entries button:enabled, .menu-entries input:enabled, .menu-entries select:enabled'
  ) ?? [])
}

function openMenu(item: MenuItem, level: number, focus = false) {
  if (!item.enabled || item.kind !== 'menu') return
  clearHoverTimer()
  const nextPath = level === 0 ? [item.id] : [...path.value.slice(0, level), item.id]
  const unchanged = nextPath.length === path.value.length && nextPath.every((id, i) => path.value[i] === id)
  if (!unchanged && document.activeElement instanceof HTMLInputElement) {
    const activePanel = document.activeElement.closest('.menu-popup')
    const sameRoot = level > 0 && activePanel && activePanel === panels.get(level - 1)
    if (!sameRoot) document.activeElement.blur()
  }
  path.value = nextPath
  if (!unchanged) bridge?.postMessage({ type: 'openMenu', id: item.id })
  nextTick(() => {
    positionPanels()
    const el = panels.get(level)
    if (el && !unchanged) el.scrollTop = 0
    if (focus) controls(level)[0]?.focus()
  })
}

function hoverEntry(item: MenuItem, level: number) {
  clearHoverTimer()
  if (item.kind === 'menu' && item.enabled) {
    if (path.value[level + 1] !== item.id) openMenu(item, level + 1, false)
    return
  }
  if (path.value.length > level + 1) {
    hoverTimer = window.setTimeout(() => {
      hoverTimer = 0
      if (path.value.length > level + 1) {
        path.value = path.value.slice(0, level + 1)
        nextTick(positionPanels)
      }
    }, 120)
  }
}

function closeMenu(focus = false) {
  clearHoverTimer()
  if (document.activeElement instanceof HTMLInputElement) document.activeElement.blur()
  const id = path.value[0]
  if (id && focus) rootButton(id)?.focus()
  path.value = []
  positions.value = {}
}

function closeSubmenu(level: number) {
  clearHoverTimer()
  if (level <= 0) return closeMenu(true)
  const closed = path.value[level]
  path.value = path.value.slice(0, level)
  nextTick(() => {
    positionPanels()
    if (closed) panels.get(level - 1)?.querySelector<HTMLButtonElement>(`[data-menu-id="${CSS.escape(closed)}"]`)?.focus()
  })
}

function activate(item: MenuItem, level = -1) {
  if (!item.enabled) return
  if (item.kind === 'menu') {
    if (level === 0 && path.value[0] === item.id) closeMenu(true)
    else openMenu(item, Math.max(0, level), true)
  } else if (item.kind === 'action') {
    closeMenu(true)
    bridge?.postMessage({ type: 'invokeMenu', id: item.id })
  }
}

function commit(item: MenuItem, event: Event) {
  const value = (event.target as HTMLInputElement | HTMLSelectElement).value
  if (item.enabled && item.value !== value)
    bridge?.postMessage({ type: 'invokeMenu', id: item.id, value })
}

function switchRoot(delta: number) {
  const roots = menus.value.filter(node => node.enabled)
  const index = roots.findIndex(node => node.id === path.value[0])
  if (index < 0 || roots.length === 0) return
  const target = roots[(index + delta + roots.length) % roots.length]
  if (!target) return
  if (target.kind === 'menu') openMenu(target, 0, true)
  else {
    closeMenu()
    rootButton(target.id)?.focus()
  }
}

function rootKey(event: KeyboardEvent, item: MenuItem) {
  const roots = menus.value.filter(node => node.enabled)
  const index = roots.findIndex(node => node.id === item.id)
  let target: MenuItem | undefined
  switch (event.key) {
    case 'ArrowDown': case 'ArrowUp':
      event.preventDefault()
      openMenu(item, 0, true)
      return
    case 'ArrowRight': target = roots[(index + 1) % roots.length]; break
    case 'ArrowLeft': target = roots[(index + roots.length - 1) % roots.length]; break
    case 'Home': target = roots[0]; break
    case 'End': target = roots.at(-1); break
    default: return
  }
  event.preventDefault()
  if (target) {
    rootButton(target.id)?.focus()
    if (current.value) {
      if (target.kind === 'menu') openMenu(target, 0)
      else closeMenu()
    }
  }
}

function panelKey(event: KeyboardEvent, level: number) {
  const target = event.target as HTMLElement
  if (target instanceof HTMLInputElement || target instanceof HTMLSelectElement) {
    if (event.key === 'Enter' && !event.isComposing && target instanceof HTMLInputElement) {
      target.blur()
      closeMenu(true)
    }
    return
  }
  if (event.key === 'ArrowRight') {
    const child = trail.value[level]?.children?.find(item => item.id === target.dataset.menuId)
    if (child?.kind === 'menu' && child.enabled) openMenu(child, level + 1, true)
    else switchRoot(1)
  } else if (event.key === 'ArrowLeft') {
    if (level > 0) closeSubmenu(level)
    else switchRoot(-1)
  } else {
    const items = controls(level)
    const index = items.indexOf(target)
    let indexToFocus: number
    switch (event.key) {
      case 'ArrowDown': indexToFocus = (index + 1) % items.length; break
      case 'ArrowUp': indexToFocus = (index - 1 + items.length) % items.length; break
      case 'Home': indexToFocus = 0; break
      case 'End': indexToFocus = items.length - 1; break
      default: return
    }
    items[indexToFocus]?.focus()
  }
  event.preventDefault()
}

function focusMenu() {
  if (current.value) closeMenu(true)
  else toolbar.value?.querySelector<HTMLButtonElement>('button:enabled')?.focus()
}

function shortcut(event: KeyboardEvent) {
  if (event.key === 'Escape' && context.value) {
    context.value = undefined
    return
  }
  if (event.key === 'Escape' && current.value) {
    event.preventDefault()
    closeMenu(true)
    return
  }
  if (event.key === 'F10' && !event.shiftKey) {
    event.preventDefault()
    focusMenu()
    return
  }
  if (!event.ctrlKey || event.altKey || event.shiftKey || event.metaKey || event.target instanceof HTMLInputElement) return
  const key = event.key.toUpperCase()
  if (['A', 'B', 'G', 'N', 'R', 'S', 'W'].includes(key)) {
    event.preventDefault()
    bridge?.postMessage({ type: 'workspaceKey', key: key.charCodeAt(0) })
  }
}

function drop(event: DragEvent) {
  const files = Array.from(event.dataTransfer?.files ?? [])
  if (!files.length) return
  closeMenu()
  bridge?.postMessageWithAdditionalObjects?.({ type: 'workspaceDrop' }, files)
}

function windowBlur() {
  if (current.value) closeMenu()
  context.value = undefined
}

onMounted(() => {
  bridge?.addEventListener('message', receive)
  bridge?.postMessage({ type: 'ready' })
  closeMenu()
  window.addEventListener('keydown', shortcut)
  window.addEventListener('resize', positionPanels)
  window.addEventListener('blur', windowBlur)
})

onUnmounted(() => {
  clearHoverTimer()
  bridge?.removeEventListener('message', receive)
  window.removeEventListener('keydown', shortcut)
  window.removeEventListener('resize', positionPanels)
  window.removeEventListener('blur', windowBlur)
})
</script>

<template>
  <div class="menu-shell" :style="{ '--explorer-width': explorerWidth + 'px', '--properties-height': propertiesHeight + 'px' }"
    @dragover.prevent @drop.prevent="drop">
    <div v-if="current || context" class="dismiss-menu" @pointerdown="closeMenu(); context = undefined" />
    <nav ref="toolbar" class="menu-bar" role="menubar" aria-label="应用菜单">
      <button v-for="item in menus" :key="item.id" type="button" role="menuitem"
        :data-menu-id="item.id" :disabled="!item.enabled" :title="item.title"
        :aria-haspopup="item.kind === 'menu' ? 'menu' : undefined"
        :aria-expanded="item.kind === 'menu' ? path[0] === item.id : undefined"
        @click="activate(item, 0)" @keydown="rootKey($event, item)"
        @pointerenter="current && path[0] !== item.id && openMenu(item, 0)">
        {{ item.label }}
      </button>
      <span v-if="!bridge" class="desktop-hint">请打开 HarukaStudio 桌面程序。</span>
    </nav>
    <div class="command-ribbon" role="toolbar" aria-label="快捷操作">
      <div v-for="group in ribbonGroups" :key="group.label" class="command-group" role="group" :aria-label="group.label">
        <div class="command-row">
          <button v-for="action in group.actions" :key="action.id" type="button"
            :disabled="!commandItems.get(action.id)?.enabled"
            :aria-label="group.label + '：' + (commandItems.get(action.id)?.label ?? action.label)"
            :title="commandItems.get(action.id)?.title || commandItems.get(action.id)?.label || action.label"
            @click="runCommand(action.id)">
            <StudioIcon :name="action.icon" /><span>{{ action.label }}</span>
          </button>
        </div>
        <span class="group-label" aria-hidden="true">{{ group.label }}</span>
      </div>
    </div>
    <WebChrome />
    <div ref="workspace" class="workspace">
      <div class="preview-panes">
        <iframe v-for="(view, i) in ['preview', 'dump']" v-show="activePreview === i" :key="view"
          :src="'?view=' + view" :data-view="view" :title="i === 0 ? '预览' : '序列化数据'" />
      </div>
      <div class="pane-resize vertical" role="separator" aria-label="调整资源浏览区宽度"
        aria-orientation="vertical" tabindex="0" @pointerdown="resizePane($event, 'x')" @keydown="resizeKey($event, 'x')" />
      <div class="explorer-panes">
        <div class="explorer-views">
          <iframe v-for="(view, i) in ['scene', 'assets', 'classes']" v-show="activeExplorer === i" :key="view"
            :src="'?view=' + view" :data-view="view" :title="['场景层级', '资源列表', '资源类型'][i]" />
        </div>
        <div class="pane-resize horizontal" role="separator" aria-label="调整属性面板高度"
          aria-orientation="horizontal" tabindex="0" @pointerdown="resizePane($event, 'y')" @keydown="resizeKey($event, 'y')" />
        <iframe src="?view=properties" data-view="properties" title="属性" />
      </div>
    </div>
    <footer class="workspace-status">
      <span role="status" :title="status">{{ status }}</span>
      <progress v-if="busy" :value="progress || undefined" max="100" aria-label="操作进度" />
    </footer>
    <dialog ref="dialog" class="studio-dialog" :class="dialogView" @cancel.prevent="bridge?.postMessage({ type: 'dialogClose' })">
      <header>
        <span>{{ dialogNames[dialogView] }}</span>
        <button type="button" aria-label="关闭" @click="bridge?.postMessage({ type: 'dialogClose' })">×</button>
      </header>
      <iframe v-if="dialogView" :src="'?view=' + dialogView" :data-view="dialogView" :title="dialogNames[dialogView]" />
    </dialog>
    <section v-if="context" class="menu-popup context-popup" role="menu"
      :style="{ left: context.x + 'px', top: context.y + 'px' }">
      <button v-for="item in context.items" :key="item.id" type="button" role="menuitem" :disabled="!item.enabled"
        @click="activate(item); context = undefined">{{ item.label }}</button>
    </section>
    <section v-for="(menu, level) in trail" :key="menu.id" :ref="el => setPanelRef(level, el)"
      class="menu-popup" :class="{ 'menu-submenu': level > 0 }" role="menu" :aria-label="menu.label"
      :style="{ left: (positions[level]?.left ?? 0) + 'px', top: (positions[level]?.top ?? 27) + 'px', zIndex: 2 + level, visibility: positions[level] ? 'visible' : 'hidden' }"
      @pointerenter="clearHoverTimer" @scroll="positionPanels" @keydown="panelKey($event, level)">
      <div class="menu-entries">
        <template v-for="item in menu.children" :key="item.id">
          <hr v-if="item.kind === 'separator'" role="separator">
          <div v-else-if="item.kind === 'heading'" class="menu-heading">{{ item.label }}</div>
          <label v-else-if="item.kind === 'select' || item.kind === 'text'" class="menu-field" :title="item.title"
            @pointerenter="hoverEntry(item, level)">
            <span>{{ item.label }}</span>
            <select v-if="item.kind === 'select' && !item.editable" :value="item.value" :disabled="!item.enabled"
              @change="commit(item, $event)">
              <option v-if="!item.options?.includes(item.value ?? '')" :value="item.value ?? ''">{{ item.value }}</option>
              <option v-for="choice in item.options" :key="choice" :value="choice">{{ choice }}</option>
            </select>
            <template v-else>
              <input :value="draft?.id === item.id ? draft.value : item.value" :disabled="!item.enabled"
                :list="item.kind === 'select' ? 'options-' + item.id : undefined"
                @input="draft = { id: item.id, value: ($event.target as HTMLInputElement).value }"
                @change="commit(item, $event)" @blur="draft = undefined">
              <datalist v-if="item.kind === 'select'" :id="'options-' + item.id">
                <option v-for="choice in item.options" :key="choice" :value="choice" />
              </datalist>
            </template>
          </label>
          <button v-else type="button" :role="item.checkable ? 'menuitemcheckbox' : 'menuitem'"
            :aria-checked="item.checkable ? item.checked : undefined" :data-menu-id="item.id"
            :aria-haspopup="item.kind === 'menu' ? 'menu' : undefined"
            :aria-expanded="item.kind === 'menu' ? path[level + 1] === item.id : undefined"
            :title="item.title" :disabled="!item.enabled"
            @pointerenter="hoverEntry(item, level)"
            @click="activate(item, level + 1)">
            <span class="checkmark" aria-hidden="true">{{ item.checked ? '✓' : '' }}</span>
            <span>{{ item.label }}</span>
            <span v-if="item.kind === 'menu'" class="forward" aria-hidden="true">›</span>
          </button>
        </template>
      </div>
    </section>
  </div>
</template>
