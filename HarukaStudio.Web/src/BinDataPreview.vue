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
  links: { path: string; hash: number; translation: string | null; length?: number | null }[]
  betaDanicaId: number | null
  avatars: { id: number; nameHash: number; descHash: number; icon: string; sideIcon: string
    idOffset: number; nameOffset: number; descOffset: number; name: string | null; description: string | null
    depotId: number; candidates: number[]; canPreviewSkills: boolean }[] | null
  mapSource: string | null
}
</script>

<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { bridge } from './bridge'
import SkillPanel from './SkillPanel.vue'
const { report, revision } = defineProps<{ report: BinDataReport; revision: number }>()
defineEmits<{ importMap: [] }>()
const showHex = ref(!report.recognized)
const hexKey = ref(report.selectedKey)
const query = ref('')
const openAvatar = ref<number | null>(null)
interface BetaAvatarText { type: string; revision: number; name?: string; description?: string; source?: string; notice?: string }
const nativeText = ref<BetaAvatarText>()
function receiveBetaText(event: MessageEvent) {
  const data = event.data as BetaAvatarText | null
  if (data?.type === 'betaAvatarText' && data.revision === revision) nativeText.value = data
}
onMounted(() => {
  if (report.betaDanicaId == null) return
  bridge?.addEventListener('message', receiveBetaText)
  bridge?.postMessage({ type: 'previewBetaAvatarText', revision })
})
onUnmounted(() => bridge?.removeEventListener('message', receiveBetaText))
const matches = computed(() => {
  const needle = query.value.trim().toLowerCase()
  return report.rows?.filter(row => !needle || row.some(value => value != null && String(value).toLowerCase().includes(needle))) ?? []
})
const avatars = computed(() => {
  const needle = query.value.trim().toLowerCase()
  const rows = report.avatars?.map(a => a.id === report.betaDanicaId && nativeText.value?.name
    ? { ...a, name: nativeText.value.name, description: nativeText.value.description ?? a.description } : a)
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
      <p class="muted">匹配 {{ size(matches.length) }} 行<span v-if="matches.length > 40">，显示前 40 行</span>。</p>
      <div class="row-table"><table>
        <thead><tr><th v-for="c in report.columns" :key="c">{{ c }}</th></tr></thead>
        <tbody><tr v-for="row in matches.slice(0, 40)" :key="String(row[0])">
          <td v-for="(value, i) in row" :key="i">{{ value ?? '—' }}</td>
        </tr></tbody>
      </table></div>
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
        <p v-if="report.betaDanicaId" class="muted">{{ nativeText?.notice ?? (nativeText?.name
          ? '达妮卡的角色与技能原文来自本机测试服简中包。其他角色按哈希查询当前词典。'
          : '正在读取本机测试服的达妮卡简中原文…') }}</p>
        <label>查找角色 <input v-model="query" type="search" placeholder="中文名、ID、图标或哈希"></label>
        <p v-if="!avatars.length" class="muted">没有匹配的角色。</p>
        <section v-for="a in avatars" :key="a.id" class="avatar-record">
          <h3>{{ a.name ?? a.icon }} <small>#{{ a.id }} · 0x{{ hex(a.idOffset, 4) }}</small></h3>
          <dl>
            <dt>nameTextMapHash</dt><dd>{{ a.nameHash }} · 0x{{ hex(a.nameOffset, 4) }} · {{ a.name ?? (report.mapSource ? '未收录' : '待导入') }}</dd>
            <dt>descTextMapHash</dt><dd>{{ a.descHash }} · 0x{{ hex(a.descOffset, 4) }}<br>{{ a.description ?? (report.mapSource ? '未收录' : '待导入') }}</dd>
            <dt>iconName</dt><dd>{{ a.icon }}</dd><dt>sideIconName</dt><dd>{{ a.sideIcon }}</dd>
            <dt>skillDepotId</dt><dd>{{ a.depotId }}</dd>
            <template v-if="a.candidates.length"><dt>候选技能组</dt><dd>{{ a.candidates.join('，') }}</dd></template>
          </dl>
          <details v-if="a.id === report.betaDanicaId && nativeText?.source" class="source">
            <summary>测试服简中来源</summary><p>{{ nativeText.source }}</p>
          </details>
          <button v-if="a.canPreviewSkills" type="button" :aria-expanded="openAvatar === a.id"
            @click="openAvatar = openAvatar === a.id ? null : a.id">{{ openAvatar === a.id ? '收起技能' : '查看技能' }}</button>
          <SkillPanel v-if="openAvatar === a.id" :revision="revision" :avatar-id="a.id" :depot-id="a.depotId"
            :candidates="a.candidates" :has-map="!!report.mapSource" />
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
.row-table { overflow-x: auto; }
.row-table th { white-space: nowrap; }
pre { overflow-x: auto; margin: 6px 0; padding: 8px; background: var(--studio-bg); }
details { margin-top: 14px; border-top: 1px solid var(--studio-line); padding-top: 8px; }
summary { cursor: pointer; }
label { display: block; margin: 6px 0; }
select, button, input { font: inherit; color: var(--studio-text); background: var(--studio-raised); border: 1px solid var(--studio-line); border-radius: 3px; padding: 2px 5px; }
</style>
