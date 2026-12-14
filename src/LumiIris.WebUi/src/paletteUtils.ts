import type { CustomThemePalette, DesktopUiThemeStyle } from './types'

export const PRESET_PALETTES: CustomThemePalette[] = [
  {
    id: 'sakura',
    name: '樱雾蔷薇',
    accentHex: '#E15B8C',
    stageLightHex: '#FFF9FB',
    sidebarLightHex: '#FCEEF4',
    stageDarkHex: '#20151B',
    sidebarDarkHex: '#160E13',
  },
  {
    id: 'mint',
    name: '薄荷青瓷',
    accentHex: '#0D9488',
    stageLightHex: '#F7FEFD',
    sidebarLightHex: '#EBFBF7',
    stageDarkHex: '#111F1E',
    sidebarDarkHex: '#0B1514',
  },
  {
    id: 'cobalt',
    name: '星海琉璃',
    accentHex: '#2563EB',
    stageLightHex: '#F8FAFF',
    sidebarLightHex: '#EDF3FF',
    stageDarkHex: '#111827',
    sidebarDarkHex: '#0B101D',
  },
  {
    id: 'amber',
    name: '流金琥珀',
    accentHex: '#D97706',
    stageLightHex: '#FFFDF7',
    sidebarLightHex: '#FDF5E2',
    stageDarkHex: '#211A11',
    sidebarDarkHex: '#16110B',
  },
  {
    id: 'iris',
    name: '幻夜紫晶',
    accentHex: '#7C3AED',
    stageLightHex: '#FAF8FF',
    sidebarLightHex: '#F1EAFF',
    stageDarkHex: '#191426',
    sidebarDarkHex: '#110D1B',
  },
  {
    id: 'crimson',
    name: '绯红暗房',
    accentHex: '#DC2626',
    stageLightHex: '#FFF8F8',
    sidebarLightHex: '#FEECEC',
    stageDarkHex: '#221414',
    sidebarDarkHex: '#170D0D',
  },
]

const OVERRIDE_CSS_VARS = [
  '--accent',
  '--accent-fg',
  '--surface-active',
  '--surface-active-fg',
  '--accent-soft',
  '--accent-soft-fg',
  '--ring-focus',
  '--accent-glow',
  '--stage-bg',
  '--sidebar-bg',
  '--frame-bg',
  '--surface',
  '--surface-muted',
  '--canvas-bg',
]

function parseHexRgb(hex: string | null | undefined): [number, number, number] | null {
  if (!hex) return null
  const clean = hex.trim().replace(/^#/, '')
  if (!/^[0-9a-fA-F]{6}$/.test(clean)) return null
  const n = Number.parseInt(clean, 16)
  return [(n >> 16) & 255, (n >> 8) & 255, n & 255]
}

function mixHex(
  rgb: [number, number, number],
  target: [number, number, number],
  weight: number
): string {
  const r = Math.round(rgb[0] * (1 - weight) + target[0] * weight)
  const g = Math.round(rgb[1] * (1 - weight) + target[1] * weight)
  const b = Math.round(rgb[2] * (1 - weight) + target[2] * weight)
  return `rgb(${r}, ${g}, ${b})`
}

export function applyCustomPaletteCssVars(
  root: HTMLElement,
  enabled: boolean,
  palette: CustomThemePalette | null | undefined,
  effectiveDark: boolean,
  uiStyle: DesktopUiThemeStyle
): void {
  if (!enabled || !palette) {
    for (const v of OVERRIDE_CSS_VARS) {
      root.style.removeProperty(v)
    }
    return
  }

  const accentRgb = parseHexRgb(palette.accentHex)
  if (!accentRgb) {
    for (const v of OVERRIDE_CSS_VARS) root.style.removeProperty(v)
    return
  }

  const [ar, ag, ab] = accentRgb
  const lum = 0.299 * ar + 0.587 * ag + 0.114 * ab
  const contrastFg = lum > 158 ? '#09090b' : '#ffffff'
  const accentCss = `#${palette.accentHex.trim().replace(/^#/, '').toUpperCase()}`

  root.style.setProperty('--accent', accentCss)
  root.style.setProperty('--accent-fg', contrastFg)
  root.style.setProperty('--surface-active', accentCss)
  root.style.setProperty('--surface-active-fg', contrastFg)
  root.style.setProperty('--ring-focus', accentCss)
  root.style.setProperty('--accent-soft', `rgba(${ar}, ${ag}, ${ab}, ${effectiveDark ? 0.22 : 0.14})`)
  root.style.setProperty('--accent-soft-fg', effectiveDark ? mixHex(accentRgb, [255, 255, 255], 0.45) : mixHex(accentRgb, [15, 15, 20], 0.22))
  root.style.setProperty('--accent-glow', 'transparent')

  const stageHex = effectiveDark ? palette.stageDarkHex : palette.stageLightHex
  const sidebarHex = effectiveDark ? palette.sidebarDarkHex : palette.sidebarLightHex
  const stageRgb = parseHexRgb(stageHex)
  const sidebarRgb = parseHexRgb(sidebarHex)

  const clearOrSet = (prop: string, val: string | null) => {
    if (val) root.style.setProperty(prop, val)
    else root.style.removeProperty(prop)
  }

  if (stageRgb) {
    const hexStage = `#${stageHex!.trim().replace(/^#/, '')}`
    if (uiStyle === 'ANTIGRAVITY') {
      const deskBg = mixHex(stageRgb, effectiveDark ? [0, 0, 0] : [203, 213, 225], effectiveDark ? 0.28 : 0.14)
      root.style.setProperty('--frame-bg', deskBg)
      root.style.setProperty('--stage-bg', deskBg)
      root.style.setProperty('--surface', hexStage)
      root.style.setProperty('--canvas-bg', mixHex(stageRgb, effectiveDark ? [0, 0, 0] : [226, 232, 240], 0.14))
    } else {
      root.style.setProperty('--stage-bg', hexStage)
      root.style.setProperty('--surface', hexStage)
      root.style.setProperty('--canvas-bg', mixHex(stageRgb, effectiveDark ? [0, 0, 0] : [228, 232, 240], 0.12))
    }
  } else {
    clearOrSet('--stage-bg', null)
    clearOrSet('--surface', null)
    clearOrSet('--canvas-bg', null)
  }

  if (sidebarRgb) {
    const hexClean = `#${sidebarHex!.trim().replace(/^#/, '')}`
    if (uiStyle === 'ANTIGRAVITY') {
      root.style.setProperty('--sidebar-bg', hexClean)
      root.style.setProperty('--frame-bg', hexClean)
      root.style.setProperty('--stage-bg', hexClean)
      root.style.setProperty('--surface-muted', mixHex(sidebarRgb, [ar, ag, ab], 0.06))
    } else {
      root.style.setProperty('--sidebar-bg', hexClean)
      root.style.setProperty('--frame-bg', hexClean)
      root.style.setProperty('--surface-muted', mixHex(sidebarRgb, [ar, ag, ab], 0.08))
    }
  } else {
    clearOrSet('--sidebar-bg', null)
    clearOrSet('--frame-bg', null)
    clearOrSet('--surface-muted', null)
  }
}
