<script lang="ts">
export interface BinDataReport {
  title: string
  assetPath: string | null
  evidence: string
  length: number
  recognized: boolean
  selectedKey: number
  configuredKey: number
  scanLimit: number
  jsonLimit: number
  hex: string
  fields: { offset: number; length: number; field: string; name: string }[] | null
  totalFields: number
  json: string | null
  columns: string[] | null
  rows: (string | number | null)[][] | null
  virtualizeRows: boolean
  links: { path: string; hash: number; translation: string | null; length?: number | null }[]
  nativeAvatarText: boolean
  depotIds: number[] | null
  promotionKind: 'avatar' | 'weapon' | null
  weaponIds: number[] | null
  promotionGroups: number[] | null
  avatars: { id: number; nameHash: number; descHash: number; icon: string; sideIcon: string
    idOffset: number; nameOffset: number; descOffset: number; name: string | null; description: string | null
    depotId: number; promoteId: number; candidates: number[]; canPreviewSkills: boolean }[] | null
  mapSource: string | null
}
</script>

<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { bridge } from './bridge'
import SkillPanel from './SkillPanel.vue'
import PromotionPanel from './PromotionPanel.vue'
const { report, revision } = defineProps<{ report: BinDataReport; revision: number }>()
defineEmits<{ importMap: [] }>()
const showHex = ref(!report.recognized)
const hexKey = ref(report.selectedKey)
const query = ref('')
const rowTable = ref<HTMLElement>()
const rowHeight = 28
const scrollTop = ref(0)
const viewportHeight = ref(0)
let tableResize: ResizeObserver | undefined
const openAvatar = ref<number | null>(null)
const openDepot = ref<number | null>(null)
const openPromotion = ref<{ kind: 'avatar' | 'weapon'; id?: number; groupId?: number } | null>(null)
interface NativeAvatarText {
  type: string; revision: number
  avatars: { id: number; name: string | null; description: string | null }[]
  source?: string; notice?: string
}
const nativeText = ref<NativeAvatarText>()
const nativeAvatars = computed(() => new Map(nativeText.value?.avatars.map(a => [a.id, a]) ?? []))
const depotIds = computed(() => new Set(report.depotIds ?? []))
const weaponIds = computed(() => new Set(report.weaponIds ?? []))
const promotionGroups = computed(() => new Set(report.promotionGroups ?? []))
function togglePromotion(kind: 'avatar' | 'weapon', id?: number, groupId?: number) {
  const current = openPromotion.value
  openPromotion.value = current?.kind === kind && current.id === id && current.groupId === groupId
    ? null : { kind, id, groupId }
}
function receiveNativeText(event: MessageEvent) {
  const data = event.data as NativeAvatarText | null
  if (data?.type === 'nativeAvatarText' && data.revision === revision) nativeText.value = data
}
function requestNativeText() {
  if (report.nativeAvatarText) bridge?.postMessage({ type: 'previewNativeAvatarText', revision })
}
onMounted(() => {
  if (report.virtualizeRows && rowTable.value) {
    const table = rowTable.value
    viewportHeight.value = table.clientHeight
    tableResize = new ResizeObserver(() => { viewportHeight.value = table.clientHeight })
    tableResize.observe(table)
  }
  bridge?.addEventListener('message', receiveNativeText)
  requestNativeText()
})
onUnmounted(() => {
  tableResize?.disconnect()
  bridge?.removeEventListener('message', receiveNativeText)
})
watch(() => revision, () => {
  nativeText.value = undefined
  openAvatar.value = null
  openDepot.value = null
  openPromotion.value = null
  requestNativeText()
})
const matches = computed(() => {
  const needle = query.value.trim().toLowerCase()
  const rows = report.rows ?? []
  return needle ? rows.filter(row => row.some(value => value != null && String(value).toLowerCase().includes(needle))) : rows
})
const firstRow = computed(() => report.virtualizeRows ? Math.max(0, Math.floor(scrollTop.value / rowHeight) - 5) : 0)
const endRow = computed(() => report.virtualizeRows
  ? Math.min(matches.value.length, firstRow.value + Math.ceil(viewportHeight.value / rowHeight) + 12)
  : matches.value.length)
const visibleRows = computed(() => report.virtualizeRows ? matches.value.slice(firstRow.value, endRow.value) : matches.value)
watch(query, () => {
  scrollTop.value = 0
  rowTable.value?.scrollTo({ top: 0 })
})
const avatars = computed(() => {
  const needle = query.value.trim().toLowerCase()
  const rows = report.avatars?.map(a => {
    const native = nativeAvatars.value.get(a.id)
    return native ? { ...a, name: native.name || a.name, description: native.description || a.description } : a
  })
  return rows?.filter(a => !needle || [a.id, a.icon, a.sideIcon, a.nameHash, a.descHash, a.name].some(
    value => value != null && String(value).toLowerCase().includes(needle))) ?? []
})
const size = (n: number) => n.toLocaleString('zh-CN')
const hex = (v: number, digits = 2) => v.toString(16).toUpperCase().padStart(digits, '0')
const source = (key: number) => key ? 'XOR 0x' + hex(key) : '原始负载'
const bytes = computed(() => atob(report.hex))
const hexDump = computed(() => {
  const rows: string[] = []
  for (let i = 0; i < bytes.value.length; i += 16) {
    const row = Array.from(bytes.value.slice(i, i + 16), c => c.charCodeAt(0) ^ hexKey.value)
    const codes = row.map(v => hex(v)).join(' ').padEnd(47, ' ')
    const ascii = row.map(v => v >= 32 && v <= 126 ? String.fromCharCode(v) : '.').join('')
    rows.push(hex(i, 8) + '  ' + codes + '  |' + ascii + '|')
  }
  return rows.join('\n')
})
</script>

<template>
  <article class="bin-report">
    <header>
      <h1>{{ report.title }}</h1>
      <p>{{ source(report.selectedKey) }} · {{ size(report.length) }} 字节</p>
    </header>
    <p>{{ report.evidence }}</p>
    <p v-if="report.assetPath" class="muted">索引路径 · {{ report.assetPath }}</p>
    <p v-if="report.scanLimit" class="muted">特效引用探测限于前 {{ size(report.scanLimit) }} 字节。</p>
    <p v-if="report.jsonLimit" class="muted">负载超过 {{ size(report.jsonLimit) }} 字节，已跳过完整 JSON 校验。</p>
    <section v-if="report.rows && report.columns">
      <h2>配置记录</h2>
      <label>查找字段 <input type="search" v-model="query" placeholder="ID、名称、哈希或数值"></label>
      <p class="muted" role="status">共 {{ size(report.rows.length) }} 行<span v-if="query.trim()">，匹配 {{ size(matches.length) }} 行</span>。</p>
      <div ref="rowTable" class="row-table" role="region" aria-label="配置记录" tabindex="0"
        @scroll.passive="scrollTop = rowTable?.scrollTop ?? 0"><table :class="{ windowed: report.virtualizeRows }"
          :style="{ '--row-height': rowHeight + 'px' }" :aria-rowcount="matches.length + 1">
        <thead><tr><th v-for="c in report.columns" :key="c">{{ c }}</th><th v-if="report.depotIds || report.weaponIds || report.promotionGroups">操作</th></tr></thead>
        <tbody>
        <tr v-if="firstRow" aria-hidden="true" class="spacer"><td :colspan="report.columns.length" :style="{ height: firstRow * rowHeight + 'px' }"></td></tr>
        <tr v-for="(row, index) in visibleRows" :key="report.promotionGroups ? `${row[0]}:${row[1]}` : String(row[0])" :aria-rowindex="firstRow + index + 2">
          <td v-for="(value, i) in row" :key="i" :title="report.virtualizeRows ? String(value ?? '—') : undefined">{{ value ?? '—' }}</td>
          <td v-if="report.depotIds || report.weaponIds || report.promotionGroups">
            <button v-if="depotIds.has(Number(row[0]))" type="button" :aria-expanded="openDepot === Number(row[0])"
              @click="openDepot = openDepot === Number(row[0]) ? null : Number(row[0])">
              {{ openDepot === Number(row[0]) ? '收起技能' : '查看技能' }}
            </button>
            <button v-if="weaponIds.has(Number(row[0]))" type="button" :aria-expanded="openPromotion?.id === Number(row[0])"
              @click="togglePromotion('weapon', Number(row[0]))">
              {{ openPromotion?.id === Number(row[0]) ? '收起突破材料' : '查看突破材料' }}
            </button>
            <button v-if="report.promotionKind && promotionGroups.has(Number(row[0]))" type="button"
              :aria-expanded="openPromotion?.groupId === Number(row[0])"
              @click="togglePromotion(report.promotionKind, undefined, Number(row[0]))">
              {{ openPromotion?.groupId === Number(row[0]) ? '收起突破材料' : '查看突破材料' }}
            </button>
          </td>
        </tr>
        <tr v-if="endRow < matches.length" aria-hidden="true" class="spacer"><td :colspan="report.columns.length" :style="{ height: (matches.length - endRow) * rowHeight + 'px' }"></td></tr>
        </tbody>
      </table></div>
      <SkillPanel v-if="openDepot != null" :key="openDepot" :revision="revision" :avatar-id="0" :depot-id="openDepot"
        :candidates="[]" :has-map="!!report.mapSource" @import-map="$emit('importMap')" />
      <PromotionPanel v-if="openPromotion" :key="`${openPromotion.kind}:${openPromotion.id}:${openPromotion.groupId}`"
        :revision="revision" :kind="openPromotion.kind" :id="openPromotion.id" :group-id="openPromotion.groupId"
        @import-map="$emit('importMap')" />
    </section>
    <section v-if="report.fields?.length">
      <h2>{{ report.recognized ? '已解析字段' : '字段线索' }}</h2>
      <table>
        <thead><tr><th>长度前缀偏移</th><th>字节数</th><th v-if="report.recognized">字段</th><th>特效引用</th></tr></thead>
        <tbody><tr v-for="f in report.fields" :key="f.offset">
          <td>0x{{ hex(f.offset, 4) }}</td><td>{{ f.length }}</td><td v-if="report.recognized">{{ f.field }}</td><td>{{ f.name }}</td>
        </tr></tbody>
      </table>
      <p v-if="report.fields.length < report.totalFields">已显示前 {{ report.fields.length }} 条。</p>
    </section>
    <section v-if="report.links.length || report.avatars">
      <h2>{{ report.avatars ? '角色记录' : '简体中文原文' }}</h2>
      <details v-if="report.mapSource" class="source"><summary>简中 TextMap 来源</summary><p>{{ report.mapSource }}</p></details>
      <button v-else type="button" @click="$emit('importMap')">导入简中 TextMap…</button>
      <template v-if="report.avatars">
        <p v-if="report.nativeAvatarText" class="muted">{{ nativeText?.notice ?? (nativeText
          ? '已按文本哈希关联可用的本机角色原文，未收录的文本可通过导入同版本词典补充。'
          : '正在读取可关联的本机简中原文…') }}</p>
        <label>查找角色 <input v-model="query" type="search" placeholder="中文名、ID、图标或哈希"></label>
        <p v-if="!avatars.length" class="muted">没有匹配的角色。</p>
        <section v-for="a in avatars" :key="a.id" class="avatar-record">
          <h3>{{ a.name ?? a.icon }} <small>#{{ a.id }} · 0x{{ hex(a.idOffset, 4) }}</small></h3>
          <dl>
            <dt>nameTextMapHash</dt><dd>{{ a.nameHash }} · 0x{{ hex(a.nameOffset, 4) }} · {{ a.name ?? (report.mapSource ? '未收录' : '待导入') }}</dd>
            <dt>descTextMapHash</dt><dd>{{ a.descHash }} · 0x{{ hex(a.descOffset, 4) }}<br>{{ a.description ?? (report.mapSource ? '未收录' : '待导入') }}</dd>
            <dt>iconName</dt><dd>{{ a.icon }}</dd><dt>sideIconName</dt><dd>{{ a.sideIcon }}</dd>
            <dt>skillDepotId</dt><dd>{{ a.depotId }}</dd>
            <template v-if="a.promoteId"><dt>avatarPromoteId</dt><dd>{{ a.promoteId }}</dd></template>
            <template v-if="a.candidates.length"><dt>候选技能组</dt><dd>{{ a.candidates.join('，') }}</dd></template>
          </dl>
          <details v-if="nativeText?.source && (nativeAvatars.get(a.id)?.name || nativeAvatars.get(a.id)?.description)" class="source">
            <summary>本机简中来源</summary><p>{{ nativeText.source }}</p>
          </details>
          <button v-if="a.canPreviewSkills" type="button" :aria-expanded="openAvatar === a.id"
            @click="openAvatar = openAvatar === a.id ? null : a.id">{{ openAvatar === a.id ? '收起技能' : '查看技能' }}</button>
          <SkillPanel v-if="openAvatar === a.id" :revision="revision" :avatar-id="a.id" :depot-id="a.depotId"
            :candidates="a.candidates" :has-map="!!report.mapSource" @import-map="$emit('importMap')" />
          <button v-if="a.promoteId" type="button" :aria-expanded="openPromotion?.kind === 'avatar' && openPromotion.id === a.id"
            @click="togglePromotion('avatar', a.id)">{{ openPromotion?.kind === 'avatar' && openPromotion.id === a.id ? '收起突破材料' : '查看突破材料' }}</button>
          <PromotionPanel v-if="openPromotion?.kind === 'avatar' && openPromotion.id === a.id"
            :revision="revision" kind="avatar" :id="a.id" @import-map="$emit('importMap')" />
        </section>
      </template>
      <table v-else>
        <thead><tr><th>字段</th><th>文本哈希</th><th>简体中文</th></tr></thead>
        <tbody><tr v-for="(link, i) in report.links" :key="i">
          <td>{{ link.path }}<small v-if="link.length != null"> · {{ link.length }} 字节</small></td><td>{{ link.hash }}</td><td class="translation">{{ link.translation ?? (report.mapSource ? '未收录' : '待导入') }}</td>
        </tr></tbody>
      </table>
    </section>
    <section v-if="report.json">
      <h2>JSON 字段</h2>
      <pre>{{ report.json }}</pre>
    </section>
    <details :open="!report.recognized" @toggle="showHex = ($event.target as HTMLDetailsElement).open">
      <summary>十六进制与 ASCII</summary>
      <template v-if="showHex">
        <label v-if="report.configuredKey">字节来源
          <select v-model.number="hexKey">
            <option :value="0">原始负载</option><option :value="report.configuredKey">{{ source(report.configuredKey) }}</option>
          </select>
        </label>
        <p v-if="bytes.length < report.length" class="muted">显示前 {{ size(bytes.length) }} 字节。</p>
        <pre>{{ hexDump || '负载为空。' }}</pre>
      </template>
    </details>
  </article>
</template>

<style scoped>
.bin-report { padding: 14px 16px 22px; font: 13px/1.5 var(--studio-font); overflow-wrap: anywhere; }
h1 { margin: 0; font-size: 18px; }
h2, summary { font-size: 14px; font-weight: 600; }
h2 { margin: 14px 0 5px; }
.source { margin: 4px 0; border: 0; padding: 0; color: var(--studio-muted); }
.source summary { font-size: 12px; font-weight: 400; }
.source p { white-space: pre-line; }
.avatar-record { padding: 8px 0; border-bottom: 1px solid var(--studio-line); }
.avatar-record h3 { margin: 0; font-size: 14px; }
.avatar-record > button { margin-top: 6px; }
small { font-weight: 400; color: var(--studio-muted); }
dl { display: grid; grid-template-columns: max-content 1fr; gap: 3px 10px; margin: 4px 0 0; }
dt { color: var(--studio-muted); }
dd { margin: 0; }
p { margin: 4px 0; }
header p, .muted { color: var(--studio-muted); }
table { border-collapse: collapse; margin: 6px 0; width: 100%; text-align: left; }
th, td { padding: 4px 7px; border-bottom: 1px solid var(--studio-line); vertical-align: top; }
th { color: var(--studio-muted); font-weight: 500; }
td, pre { font: 12px/1.5 var(--studio-mono); }
.translation { font: inherit; white-space: pre-wrap; }
.row-table { max-height: 60vh; overflow: auto; }
.row-table th { position: sticky; top: 0; background: var(--studio-bg); white-space: nowrap; }
.windowed { table-layout: fixed; min-width: 54rem; margin: 0; overflow-anchor: none; }
.windowed th:nth-child(1), .windowed th:last-child { width: 10%; }
.windowed th:nth-child(5) { width: 29%; }
.windowed td { box-sizing: border-box; height: var(--row-height); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.windowed .spacer td { border: 0; padding: 0; }
pre { overflow-x: auto; margin: 6px 0; padding: 8px; background: var(--studio-bg); }
details { margin-top: 14px; border-top: 1px solid var(--studio-line); padding-top: 8px; }
summary { cursor: pointer; }
label { display: block; margin: 6px 0; }
select, button, input { font: inherit; color: var(--studio-text); background: var(--studio-raised); border: 1px solid var(--studio-line); border-radius: 3px; padding: 2px 5px; }
</style>
