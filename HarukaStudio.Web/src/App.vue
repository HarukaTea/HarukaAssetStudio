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
const panel = ref<HTMLElement>()
const toolbar = ref<HTMLElement>()
const left = ref(0)
const draft = ref<{ id: string, value: string }>()
const activePreview = ref(0)
const activeExplorer = ref(0)
const explorerWidth = ref(355)
const propertiesHeight = ref(250)
const workspace = ref<HTMLElement>()
const status = ref('Ready')
const progress = ref(0)
const busy = ref(false)
const dialogView = ref('')
const dialog = ref<HTMLDialogElement>()
const dialogNames: Record<string, string> = {
  about: 'About HarukaStudio', map: 'Asset Browser', 'export-options': 'Export options'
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
  { label: 'Load', actions: [
    { id: 'loadFileToolStripMenuItem', icon: 'file', label: 'File' },
    { id: 'loadFolderToolStripMenuItem', icon: 'folder', label: 'Folder' }
  ] },
  { label: 'Maps', actions: [
    { id: 'assetBrowserToolStripMenuItem', icon: 'browser', label: 'Asset browser' }
  ] },
  { label: 'Export', actions: [
    { id: 'exportSelectedAssetsMenuItem', icon: 'export', label: 'Selected' },
    { id: 'exportAllAssetsMenuItem', icon: 'stack', label: 'All assets' },
    { id: 'showExpOpt', icon: 'settings', label: 'Options' }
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

function positionPanel() {
  const id = path.value[0]
  if (!id || !panel.value) return
  const anchor = rootButton(id)?.getBoundingClientRect().left ?? 0
  left.value = Math.max(2, Math.min(anchor, innerWidth - panel.value.offsetWidth - 2))
}

function controls() {
  return Array.from(panel.value?.querySelectorAll<HTMLElement>(
    '.menu-entries button:enabled, .menu-entries input:enabled, .menu-entries select:enabled'
  ) ?? [])
}

function openMenu(item: MenuItem, root: boolean, focus = false) {
  if (!item.enabled || item.kind !== 'menu') return
  if (document.activeElement instanceof HTMLInputElement) document.activeElement.blur()
  if (root) left.value = rootButton(item.id)?.offsetLeft ?? 0
  path.value = root ? [item.id] : [...path.value, item.id]
  bridge?.postMessage({ type: 'openMenu', id: item.id })
  nextTick(() => {
    positionPanel()
    if (panel.value) panel.value.scrollTop = 0
    if (focus) controls()[0]?.focus()
  })
}

function closeMenu(focus = false) {
  if (document.activeElement instanceof HTMLInputElement) document.activeElement.blur()
  const id = path.value[0]
  if (id && focus) rootButton(id)?.focus()
  path.value = []
}

function back() {
  if (path.value.length < 2) return closeMenu(true)
  const previous = path.value.pop()!
  nextTick(() => {
    positionPanel()
    panel.value?.querySelector<HTMLButtonElement>(`[data-menu-id="${CSS.escape(previous)}"]`)?.focus()
  })
}

function activate(item: MenuItem, root = false) {
  if (!item.enabled) return
  if (item.kind === 'menu') {
    if (root && path.value[0] === item.id) closeMenu(true)
    else openMenu(item, root, true)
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

function rootKey(event: KeyboardEvent, item: MenuItem) {
  const roots = menus.value.filter(node => node.enabled)
  const index = roots.findIndex(node => node.id === item.id)
  let target: MenuItem | undefined
  switch (event.key) {
    case 'ArrowDown': case 'ArrowUp':
      event.preventDefault()
      openMenu(item, true, true)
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
      if (target.kind === 'menu') openMenu(target, true)
      else closeMenu()
    }
  }
}

function panelKey(event: KeyboardEvent) {
  const target = event.target as HTMLElement
  if (target instanceof HTMLInputElement || target instanceof HTMLSelectElement) {
    if (event.key === 'Enter' && !event.isComposing && target instanceof HTMLInputElement) {
      target.blur()
      closeMenu(true)
    }
    return
  }
  if (event.key === 'ArrowRight') {
    const child = current.value?.children?.find(item => item.id === target.dataset.menuId)
    if (child?.kind === 'menu') openMenu(child, false, true)
  } else if (event.key === 'ArrowLeft') back()
  else {
    const items = controls()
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
  window.addEventListener('resize', positionPanel)
  window.addEventListener('blur', windowBlur)
})

onUnmounted(() => {
  bridge?.removeEventListener('message', receive)
  window.removeEventListener('keydown', shortcut)
  window.removeEventListener('resize', positionPanel)
  window.removeEventListener('blur', windowBlur)
})
</script>

<template>
  <div class="menu-shell" :style="{ '--explorer-width': explorerWidth + 'px', '--properties-height': propertiesHeight + 'px' }"
    @dragover.prevent @drop.prevent="drop">
    <div v-if="current || context" class="dismiss-menu" @pointerdown="closeMenu(); context = undefined" />
    <nav ref="toolbar" class="menu-bar" role="menubar" aria-label="Application">
      <button v-for="item in menus" :key="item.id" type="button" role="menuitem"
        :data-menu-id="item.id" :disabled="!item.enabled" :title="item.title"
        :aria-haspopup="item.kind === 'menu' ? 'menu' : undefined"
        :aria-expanded="item.kind === 'menu' ? path[0] === item.id : undefined"
        @click="activate(item, true)" @keydown="rootKey($event, item)"
        @pointerenter="current && path[0] !== item.id && openMenu(item, true)">
        {{ item.label }}
      </button>
      <span v-if="!bridge" class="desktop-hint">Open HarukaStudio to use the desktop workspace.</span>
    </nav>
    <div class="command-ribbon" role="toolbar" aria-label="Quick actions">
      <div v-for="group in ribbonGroups" :key="group.label" class="command-group" role="group" :aria-label="group.label">
        <div class="command-row">
          <button v-for="action in group.actions" :key="action.id" type="button"
            :disabled="!commandItems.get(action.id)?.enabled"
            :aria-label="group.label + ': ' + (commandItems.get(action.id)?.label ?? action.label)"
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
          :src="'?view=' + view" :data-view="view" :title="i === 0 ? 'Preview' : 'Dump'" />
      </div>
      <div class="pane-resize vertical" role="separator" aria-label="Resize Explorer"
        aria-orientation="vertical" tabindex="0" @pointerdown="resizePane($event, 'x')" @keydown="resizeKey($event, 'x')" />
      <div class="explorer-panes">
        <div class="explorer-views">
          <iframe v-for="(view, i) in ['scene', 'assets', 'classes']" v-show="activeExplorer === i" :key="view"
            :src="'?view=' + view" :data-view="view" :title="view" />
        </div>
        <div class="pane-resize horizontal" role="separator" aria-label="Resize Properties"
          aria-orientation="horizontal" tabindex="0" @pointerdown="resizePane($event, 'y')" @keydown="resizeKey($event, 'y')" />
        <iframe src="?view=properties" data-view="properties" title="Properties" />
      </div>
    </div>
    <footer class="workspace-status">
      <span role="status" :title="status">{{ status }}</span>
      <progress v-if="busy" :value="progress || undefined" max="100" aria-label="Operation progress" />
    </footer>
    <dialog ref="dialog" class="studio-dialog" :class="dialogView" @cancel.prevent="bridge?.postMessage({ type: 'dialogClose' })">
      <header>
        <span>{{ dialogNames[dialogView] }}</span>
        <button type="button" aria-label="Close" @click="bridge?.postMessage({ type: 'dialogClose' })">×</button>
      </header>
      <iframe v-if="dialogView" :src="'?view=' + dialogView" :data-view="dialogView" :title="dialogNames[dialogView]" />
    </dialog>
    <section v-if="context" class="menu-popup context-popup" role="menu"
      :style="{ left: context.x + 'px', top: context.y + 'px' }">
      <button v-for="item in context.items" :key="item.id" type="button" role="menuitem" :disabled="!item.enabled"
        @click="activate(item); context = undefined">{{ item.label }}</button>
    </section>
    <section v-if="current" ref="panel" class="menu-popup" role="menu"
      :aria-label="current.label" :style="{ left: left + 'px' }" @keydown="panelKey">
      <button v-if="trail.length > 1" class="menu-back" type="button" role="menuitem"
        :aria-label="'Back to ' + trail[trail.length - 2].label" @click="back">
        <span aria-hidden="true">‹</span>{{ current.label }}
      </button>
      <div class="menu-entries">
        <template v-for="item in current.children" :key="item.id">
          <hr v-if="item.kind === 'separator'" role="separator">
          <div v-else-if="item.kind === 'heading'" class="menu-heading">{{ item.label }}</div>
          <label v-else-if="item.kind === 'select' || item.kind === 'text'" class="menu-field" :title="item.title">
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
            :aria-haspopup="item.kind === 'menu' ? 'menu' : undefined" :title="item.title"
            :disabled="!item.enabled" @click="activate(item)">
            <span class="checkmark" aria-hidden="true">{{ item.checked ? '✓' : '' }}</span>
            <span>{{ item.label }}</span>
            <span v-if="item.kind === 'menu'" class="forward" aria-hidden="true">›</span>
          </button>
        </template>
      </div>
    </section>
  </div>
</template>
