<script setup lang="ts">
import { computed } from 'vue'

const props = defineProps<{ type: string }>()
const paths = {
  folder: 'M2 4h4l1.5 1.5H14v7H2z',
  image: 'M2 2.5h12v11H2z M3.5 11l3.2-3.5 2.1 2 1.7-2 2.2 2.8 M6 5.5h.1',
  cube: 'M8 1.8 14 5v6l-6 3.3L2 11V5z M2 5l6 3.1L14 5 M8 8.1v6',
  audio: 'M6 11.4V4l7-1.3v7.4 M6 11.4c0 2.5-4.4 3.3-4.4 1.1S6 9.6 6 11.4z M13 10.1c0 2.4-4.4 3.2-4.4 1S13 8.1 13 10.1z',
  animation: 'M2 4h12v9H2z M2 7h12 M4 4l1.5 3 M8 4l1.5 3 M7 8.6l3 1.5-3 1.5z',
  file: 'M3.5 1.7H9l3.5 3.6v9H3.5z M9 2v3.5h3.2 M5.8 8.5h4.5 M5.8 11h3.4',
  search: 'M10.3 10.3l3.2 3.2 M11.6 7A4.6 4.6 0 1 1 2.4 7a4.6 4.6 0 1 1 9.2 0z'
}
const kind = computed(() => {
  switch (props.type) {
    case 'Folder': return 'folder'
    case 'Sprite': case 'Texture2D': case 'Texture': case 'Material': return 'image'
    case 'GameObject': case 'Mesh': case 'Transform': return 'cube'
    case 'AudioClip': return 'audio'
    case 'AnimationClip': case 'Animator': return 'animation'
    case 'Search': return 'search'
    default: return 'file'
  }
})
</script>
<template>
  <svg :class="kind" viewBox="0 0 16 16" aria-hidden="true"><path :d="paths[kind]"/></svg>
</template>
<style scoped>
svg { width: 14px; height: 14px; flex: none; fill: none; stroke: currentColor; stroke-width: 1.35; stroke-linejoin: round; stroke-linecap: round; color: var(--studio-muted); }
.folder { color: #d3ad69; }
.cube { color: #89b6d3; }
.image { color: #79bfa4; }
.animation { color: #ba9bce; }
.audio { color: #d8bc77; }
</style>
