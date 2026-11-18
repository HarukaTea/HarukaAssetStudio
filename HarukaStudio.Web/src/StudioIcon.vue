<script setup lang="ts">
defineProps<{ name: 'file' | 'folder' | 'browser' | 'export' | 'stack' | 'settings' | 'preview' | 'dump' | 'explorer' }>()
</script>

<template>
  <svg class="studio-icon" :class="'icon-' + name" width="20" height="20" viewBox="0 0 24 24"
    fill="none" stroke="currentColor" stroke-width="1.65" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
    <g v-if="name === 'file'">
      <path d="M5 2.75h9l5 5v13.5H5z" fill="currentColor" fill-opacity=".13"/>
      <path d="M14 3v5h5M8.5 12h7M8.5 15.5h5"/>
    </g>
    <g v-else-if="name === 'folder'">
      <path d="M2.5 8V5.5h7l2 2h8v3"/>
      <path d="M2.5 9.5h19l-3 10h-16z" fill="currentColor" fill-opacity=".23"/>
    </g>
    <g v-else-if="name === 'browser'">
      <rect x="2.5" y="4" width="19" height="16" rx="1.6" fill="currentColor" fill-opacity=".1"/>
      <path d="M3 8.5h18M8.5 9v10M12 12.5h6M12 16h4"/>
    </g>
    <g v-else-if="name === 'export'">
      <path d="M3.5 11v9h17v-9M12 15V3m-4 4 4-4 4 4"/>
    </g>
    <g v-else-if="name === 'stack'">
      <path d="m12 2.5 9.5 5-9.5 5-9.5-5z" fill="currentColor" fill-opacity=".17"/>
      <path d="m2.5 12 9.5 5 9.5-5m-19 4.5 9.5 5 9.5-5"/>
    </g>
    <g v-else-if="name === 'settings'">
      <path d="M3 6h3m5 0h10M3 12h11m5 0h2M3 18h5m5 0h8"/>
      <circle cx="8.5" cy="6" r="2.5"/><circle cx="16.5" cy="12" r="2.5"/><circle cx="10.5" cy="18" r="2.5"/>
    </g>
    <g v-else-if="name === 'preview'">
      <path d="m12 2.5 8 4.5v10l-8 4.5-8-4.5V7zM4 7l8 4.5L20 7m-8 4.5v10"/>
    </g>
    <g v-else-if="name === 'dump'"><path d="m7.5 7-5 5 5 5m9-10 5 5-5 5m-6.5 2 4-14"/></g>
    <g v-else>
      <rect x="2.5" y="3" width="5" height="5" rx=".8"/><path d="M5 8v10h6m-6-6h6"/>
      <rect x="11" y="9.5" width="10" height="4" rx=".8"/><rect x="11" y="16.5" width="10" height="4" rx=".8"/>
    </g>
  </svg>
</template>
