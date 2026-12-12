import { createApp } from 'vue'
import './studio.css'

async function mount() {
  const view = new URLSearchParams(window.location.search).get('view')
  let component
  switch (view) {
    case 'properties': component = await import('./Inspector.vue'); break
    case 'assets': component = await import('./AssetList.vue'); break
    case 'about': component = await import('./About.vue'); break
    case 'export-options': component = await import('./ExportOptions.vue'); break
    case 'map': component = await import('./MapBrowser.vue'); break
    case 'scene':
    case 'classes': component = await import('./TreeView.vue'); break
    case 'preview':
    case 'dump': component = await import('./Preview.vue'); break
    default: component = await import('./App.vue')
  }
  createApp(component.default).mount('#app')
}

mount()
