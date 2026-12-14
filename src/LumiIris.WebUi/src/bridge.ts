import { useEffect, useState } from 'react'
import type { AppStateDto } from './types'

declare global {
  interface Window {
    chrome?: {
      webview?: {
        postMessage: (msg: string) => void
        postMessageWithAdditionalObjects?: (msg: string, objects: unknown[]) => void
        addEventListener: (type: 'message', handler: (event: MessageEvent) => void) => void
        removeEventListener: (type: 'message', handler: (event: MessageEvent) => void) => void
      }
    }
  }
}

export function sendCmd(cmd: string, payload: Record<string, unknown> = {}) {
  const wv = window.chrome?.webview
  if (!wv) return
  wv.postMessage(JSON.stringify({ cmd, payload }))
}

export function sendDropFiles(fileList: FileList | File[]) {
  const wv = window.chrome?.webview
  const arr = Array.from(fileList)
  if (!wv || arr.length === 0) return
  if (typeof wv.postMessageWithAdditionalObjects === 'function') {
    wv.postMessageWithAdditionalObjects('dropFiles', arr)
  }
}

export function useAppState(): AppStateDto | null {
  const [state, setState] = useState<AppStateDto | null>(null)

  useEffect(() => {
    const wv = window.chrome?.webview
    if (!wv) return

    const onMessage = (event: MessageEvent) => {
      try {
        const data = typeof event.data === 'string' ? JSON.parse(event.data) : event.data
        if (data && typeof data === 'object' && 'workspace' in data) {
          setState(data as AppStateDto)
        }
      } catch {
        // ignore malformed message
      }
    }

    wv.addEventListener('message', onMessage)
    sendCmd('ready')
    return () => wv.removeEventListener('message', onMessage)
  }, [])

  return state
}
