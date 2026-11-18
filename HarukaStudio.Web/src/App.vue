<script setup lang="ts">
import { onMounted, onUnmounted, ref } from 'vue'

const version = ref('')
const webview = window.chrome?.webview

function receiveVersion(event: MessageEvent<unknown>) {
  if (typeof event.data === 'string') version.value = event.data
}

onMounted(() => {
  webview?.addEventListener('message', receiveVersion)
  webview?.postMessage('getVersion')
})

onUnmounted(() => webview?.removeEventListener('message', receiveVersion))
</script>

<template>
  <main>HarukaStudio {{ version }}</main>
</template>
