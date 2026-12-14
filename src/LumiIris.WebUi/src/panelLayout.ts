import { useCallback, useEffect, useSyncExternalStore } from 'react'

export interface PanelDimensions {
  leftWidth: number
  rightWidth: number
  topHeight: number
  bottomHeight: number
}

export const DEFAULT_PANEL_DIMS: PanelDimensions = {
  leftWidth: 272,
  rightWidth: 342,
  topHeight: 46,
  bottomHeight: 36,
}

const STORAGE_KEY = 'lumiiris.panelDims.v121'

function clampDims(raw: Partial<PanelDimensions> | null | undefined): PanelDimensions {
  const num = (v: unknown, fallback: number, min: number, max: number) =>
    typeof v === 'number' && Number.isFinite(v) ? Math.min(max, Math.max(min, Math.round(v))) : fallback
  return {
    leftWidth: num(raw?.leftWidth, DEFAULT_PANEL_DIMS.leftWidth, 210, 480),
    rightWidth: num(raw?.rightWidth, DEFAULT_PANEL_DIMS.rightWidth, 270, 540),
    topHeight: num(raw?.topHeight, DEFAULT_PANEL_DIMS.topHeight, 36, 80),
    bottomHeight: num(raw?.bottomHeight, DEFAULT_PANEL_DIMS.bottomHeight, 26, 76),
  }
}

function loadInitialDims(): PanelDimensions {
  try {
    const raw = window.localStorage.getItem(STORAGE_KEY)
    if (!raw) return { ...DEFAULT_PANEL_DIMS }
    return clampDims(JSON.parse(raw))
  } catch {
    return { ...DEFAULT_PANEL_DIMS }
  }
}

let currentDims: PanelDimensions = typeof window !== 'undefined' ? loadInitialDims() : { ...DEFAULT_PANEL_DIMS }
const listeners = new Set<() => void>()

function emitChange() {
  for (const l of listeners) l()
}

export function setPanelDimensions(patch: Partial<PanelDimensions>) {
  const next = clampDims({ ...currentDims, ...patch })
  if (
    next.leftWidth === currentDims.leftWidth &&
    next.rightWidth === currentDims.rightWidth &&
    next.topHeight === currentDims.topHeight &&
    next.bottomHeight === currentDims.bottomHeight
  ) {
    return
  }
  currentDims = next
  try {
    window.localStorage.setItem(STORAGE_KEY, JSON.stringify(next))
  } catch {
    // ignore storage errors
  }
  emitChange()
}

export function resetPanelDimension(key: keyof PanelDimensions) {
  setPanelDimensions({ [key]: DEFAULT_PANEL_DIMS[key] })
}

export function usePanelDimensions() {
  const dims = useSyncExternalStore(
    useCallback((cb: () => void) => {
      listeners.add(cb)
      return () => {
        listeners.delete(cb)
      }
    }, []),
    () => currentDims,
    () => DEFAULT_PANEL_DIMS
  )

  useEffect(() => {
    const onStorage = (e: StorageEvent) => {
      if (e.key === STORAGE_KEY) {
        currentDims = loadInitialDims()
        emitChange()
      }
    }
    window.addEventListener('storage', onStorage)
    return () => window.removeEventListener('storage', onStorage)
  }, [])

  const leftScale = Math.min(1.38, Math.max(0.95, dims.leftWidth / 245))
  const rightScale = Math.min(1.38, Math.max(0.95, dims.rightWidth / 315))
  const topScale = Math.min(1.35, Math.max(0.94, dims.topHeight / 44))
  const bottomScale = Math.min(1.35, Math.max(0.94, dims.bottomHeight / 34))

  return {
    dims,
    leftScale,
    rightScale,
    topScale,
    bottomScale,
    setPanelDimensions,
    resetPanelDimension,
  }
}
