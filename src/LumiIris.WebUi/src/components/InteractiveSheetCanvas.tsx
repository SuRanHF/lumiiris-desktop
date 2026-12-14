import React, { useCallback, useEffect, useRef, useState } from 'react'
import { motion } from 'motion/react'
import {
  ChevronLeft,
  ChevronRight,
  Grid,
  Redo2,
  RefreshCw,
  Undo2,
  ZoomIn,
  ZoomOut,
} from 'lucide-react'
import { sendCmd } from '../bridge'
import type {
  AssetItemDto,
  DesktopUiThemeStyle,
  LayoutConfig,
  LayoutPage,
  PageZoneLabelItem,
  PlacedEyeItem,
  UnitType,
} from '../types'

const CALIBRATION_COLORS = ['#00AEEF', '#EC008C', '#FFF200', '#231F20', '#9CA3AF', '#E5E7EB']

let cachedCheckerboardTile: HTMLCanvasElement | null = null
function getCheckerboardTile(): HTMLCanvasElement {
  if (cachedCheckerboardTile) return cachedCheckerboardTile
  const tile = document.createElement('canvas')
  tile.width = 24
  tile.height = 24
  const tctx = tile.getContext('2d')!
  tctx.fillStyle = '#ffffff'
  tctx.fillRect(0, 0, 12, 12)
  tctx.fillRect(12, 12, 12, 12)
  tctx.fillStyle = '#e2e6ee'
  tctx.fillRect(12, 0, 12, 12)
  tctx.fillRect(0, 12, 12, 12)
  cachedCheckerboardTile = tile
  return tile
}

function argbToCss(argb: number): string {
  const u = argb >>> 0
  const a = ((u >>> 24) & 0xff) / 255
  const r = (u >>> 16) & 0xff
  const g = (u >>> 8) & 0xff
  const b = u & 0xff
  return `rgba(${r},${g},${b},${a.toFixed(3)})`
}

function formatRulerUnit(mm: number, unit: UnitType): string {
  if (unit === 'CM') return String(Math.round(mm / 10))
  if (unit === 'INCH') return (mm / 25.4).toFixed(1)
  return String(Math.round(mm))
}

interface ContextMenuState {
  x: number
  y: number
  instanceId: string
}

export function InteractiveSheetCanvas({
  page,
  assets,
  config,
  selectedInstanceId,
  showSnapGrid,
  hasAssets,
  hasMultiplePages,
  currentPageLabel,
  currentPlanSummary,
  canUndo,
  canRedo,
  effectiveDark,
  uiStyle,
}: {
  page?: LayoutPage | null
  assets: AssetItemDto[]
  config: LayoutConfig
  selectedInstanceId?: string | null
  showSnapGrid: boolean
  hasAssets: boolean
  hasMultiplePages: boolean
  currentPageLabel: string
  currentPlanSummary: string
  canUndo: boolean
  canRedo: boolean
  effectiveDark: boolean
  uiStyle: DesktopUiThemeStyle
}) {
  const containerRef = useRef<HTMLDivElement>(null)
  const canvasRef = useRef<HTMLCanvasElement>(null)
  const imgCacheRef = useRef<Map<string, HTMLImageElement>>(new Map())

  const zoomRef = useRef(1)
  const panRef = useRef({ x: 0, y: 0 })
  const metricsRef = useRef({ basePxPerMm: 1, pxPerMm: 1, originX: 0, originY: 0, w: 600, h: 600 })
  const dragStateRef = useRef<{
    mode: 'none' | 'pan' | 'item' | 'zoneLabel'
    pastSlop: boolean
    downX: number
    downY: number
    lastX: number
    lastY: number
    itemId: string | null
    zoneKey: string | null
    offsetMmX: number
    offsetMmY: number
  }>({
    mode: 'none',
    pastSlop: false,
    downX: 0,
    downY: 0,
    lastX: 0,
    lastY: 0,
    itemId: null,
    zoneKey: null,
    offsetMmX: 0,
    offsetMmY: 0,
  })
  const lastClickRef = useRef({ time: 0, x: 0, y: 0 })
  const hoverIdRef = useRef<string | null>(null)
  const hoverZoneKeyRef = useRef<string | null>(null)

  const [zoomPct, setZoomPct] = useState(100)
  const [contextMenu, setContextMenu] = useState<ContextMenuState | null>(null)
  const [renderTick, setRenderTick] = useState(0)

  // Keep latest image urls loaded cleanly
  useEffect(() => {
    const activeUrls = new Set<string>()
    for (const a of assets) {
      activeUrls.add(a.leftRenderUrl)
      if (a.rightRenderUrl) activeUrls.add(a.rightRenderUrl)
    }

    for (const url of Array.from(imgCacheRef.current.keys())) {
      if (!activeUrls.has(url)) imgCacheRef.current.delete(url)
    }

    for (const url of activeUrls) {
      if (!imgCacheRef.current.has(url)) {
        const img = new Image()
        img.onload = () => setRenderTick((t) => t + 1)
        img.src = url
        imgCacheRef.current.set(url, img)
      }
    }
  }, [assets])

  const drawCanvas = useCallback(() => {
    const container = containerRef.current
    const canvas = canvasRef.current
    if (!container || !canvas) return

    const rect = container.getBoundingClientRect()
    const w = Math.max(100, rect.width)
    const h = Math.max(100, rect.height)
    const dpr = window.devicePixelRatio || 1

    if (canvas.width !== Math.round(w * dpr) || canvas.height !== Math.round(h * dpr)) {
      canvas.width = Math.round(w * dpr)
      canvas.height = Math.round(h * dpr)
    }

    const ctx = canvas.getContext('2d')
    if (!ctx) return

    ctx.save()
    ctx.scale(dpr, dpr)
    ctx.imageSmoothingEnabled = true
    ctx.imageSmoothingQuality = 'high'

    const activePage = page ?? { pageIndex: 0, widthMm: config.paperWidthMm || 210, heightMm: config.paperHeightMm || 297, items: [] }
    const rulerSize = 26
    const availW = Math.max(100, w - rulerSize * 1.6)
    const availH = Math.max(100, h - rulerSize * 2.4)
    const basePxPerMm = Math.min(availW / Math.max(1, activePage.widthMm), availH / Math.max(1, activePage.heightMm)) * 0.88
    const pxPerMm = basePxPerMm * zoomRef.current
    const sheetW = activePage.widthMm * pxPerMm
    const sheetH = activePage.heightMm * pxPerMm
    const originX = (w - sheetW) * 0.5 + panRef.current.x
    const originY = (h - sheetH) * 0.5 + panRef.current.y

    metricsRef.current = { basePxPerMm, pxPerMm, originX, originY, w, h }

    // Canvas workspace backdrop matched cleanly to theme
    ctx.clearRect(0, 0, w, h)
    if (uiStyle === 'CLAUDE_CODE') {
      ctx.fillStyle = effectiveDark ? '#191816' : '#f3f1ea'
    } else if (uiStyle === 'CODEX') {
      ctx.fillStyle = effectiveDark ? '#1c1c1c' : '#f6f6f6'
    } else if (uiStyle === 'ANTIGRAVITY') {
      ctx.fillStyle = effectiveDark ? '#0f131b' : '#e7ebf1'
    } else {
      ctx.fillStyle = effectiveDark ? '#0c0c0e' : '#f4f4f5'
    }
    ctx.fillRect(0, 0, w, h)

    // Subtle precision dot grid on artboard background (visible in REUI & Claude)
    if (uiStyle !== 'CODEX') {
      ctx.fillStyle = effectiveDark ? 'rgba(255,255,255,0.06)' : 'rgba(0,0,0,0.06)'
      for (let gx = 40; gx < w; gx += 22) {
        for (let gy = 40; gy < h; gy += 22) {
          ctx.fillRect(gx, gy, 1.2, 1.2)
        }
      }
    }

    // Sheet Shadow
    ctx.save()
    ctx.shadowColor = effectiveDark ? 'rgba(0,0,0,0.55)' : 'rgba(15,23,42,0.14)'
    ctx.shadowBlur = 24
    ctx.shadowOffsetY = 8
    ctx.fillStyle = '#ffffff'
    ctx.fillRect(originX, originY, sheetW, sheetH)
    ctx.restore()

    // Paper Fill (24px checkerboard if transparent)
    const bgArgb = config.backgroundColorArgb
    const isTransparent = ((bgArgb >>> 24) & 0xff) === 0
    if (isTransparent) {
      const pat = ctx.createPattern(getCheckerboardTile(), 'repeat')
      if (pat) {
        ctx.save()
        ctx.translate(originX, originY)
        ctx.fillStyle = pat
        ctx.fillRect(0, 0, sheetW, sheetH)
        ctx.restore()
      }
    } else {
      ctx.fillStyle = argbToCss(bgArgb)
      ctx.fillRect(originX, originY, sheetW, sheetH)
    }

    // Crisp 1px sheet border
    ctx.strokeStyle = effectiveDark ? 'rgba(255,255,255,0.22)' : '#cbd5e1'
    ctx.lineWidth = 1
    ctx.strokeRect(originX, originY, sheetW, sheetH)

    const visL = Math.max(originX, 0)
    const visT = Math.max(originY, 0)
    const visR = Math.min(originX + sheetW, w)
    const visB = Math.min(originY + sheetH, h)

    // Snap grid
    if (showSnapGrid && visR > visL && visB > visT) {
      const stepMm = pxPerMm >= 10 ? 5 : 10
      ctx.strokeStyle = 'rgba(59,130,246,0.14)'
      ctx.lineWidth = 0.8
      ctx.beginPath()
      const c0 = Math.max(1, Math.ceil((visL - originX) / pxPerMm / stepMm))
      for (let mm = c0 * stepMm; mm < activePage.widthMm; mm += stepMm) {
        const x = originX + mm * pxPerMm
        if (x >= visR) break
        ctx.moveTo(x, visT)
        ctx.lineTo(x, visB)
      }
      const r0 = Math.max(1, Math.ceil((visT - originY) / pxPerMm / stepMm))
      for (let mm = r0 * stepMm; mm < activePage.heightMm; mm += stepMm) {
        const y = originY + mm * pxPerMm
        if (y >= visB) break
        ctx.moveTo(visL, y)
        ctx.lineTo(visR, y)
      }
      ctx.stroke()
    }

    // Margins dashed box (reflecting safe spacing guard floor when active)
    const margins = config.margins ?? { top: 8, bottom: 8, left: 8, right: 8 }
    const safeGuard = config.safeSpacingGuardEnabled ?? true
    const effL = safeGuard ? Math.max(2, margins.left) : Math.max(0, margins.left)
    const effR = safeGuard ? Math.max(2, margins.right) : Math.max(0, margins.right)
    const effT = safeGuard ? Math.max(2, margins.top) : Math.max(0, margins.top)
    const effB = safeGuard ? Math.max(2, margins.bottom) : Math.max(0, margins.bottom)
    ctx.save()
    ctx.setLineDash([6, 6])
    ctx.strokeStyle = 'rgba(59,130,246,0.38)'
    ctx.lineWidth = 1
    ctx.strokeRect(
      originX + effL * pxPerMm,
      originY + effT * pxPerMm,
      Math.max(0, (activePage.widthMm - effL - effR) * pxPerMm),
      Math.max(0, (activePage.heightMm - effT - effB) * pxPerMm)
    )
    ctx.restore()

    // Clip to canvas region & transform to mm coordinates
    const assetMap = new Map(assets.map((a) => [a.id, a]))
    const guides = config.guides ?? {
      cutCircleEnabled: true,
      cutCircleStyle: 'DASHED',
      cutCircleColorArgb: -9736305,
      cutCircleStrokeMm: 0.18,
      crosshairEnabled: false,
      bleedMm: 0,
      irisGuideEnabled: true,
      irisGuideColorArgb: -2144992277,
      labelEnabled: true,
      labelFontSizePt: 6.5,
      colorCalibrationBarEnabled: true,
      applyShowcaseWatermark: false,
    }
    const eyeBase = config.eyeBase ?? {
      enabled: false,
      defaultDiameterMm: 14,
      colorArgb: -1,
      softRimShadowEnabled: true,
      softRimShadowStrength: 0.22,
      softRimShadowColorArgb: -7695194,
      stemGuideEnabled: false,
      stemGuideStyle: 'DASHED' as const,
      stemGuideColorArgb: -1721469813,
    }
    const bleed = Math.max(0, guides.bleedMm || 0)

    let labelColor = '#3f444c'
    if (!isTransparent) {
      const u = bgArgb >>> 0
      const lr = (u >>> 16) & 0xff
      const lg = (u >>> 8) & 0xff
      const lb = u & 0xff
      labelColor = 0.299 * lr + 0.587 * lg + 0.114 * lb > 140 ? '#1a1c20' : '#f5f6fa'
    }

    ctx.save()
    ctx.beginPath()
    ctx.rect(rulerSize, rulerSize, w - rulerSize, h - rulerSize)
    ctx.clip()
    ctx.translate(originX, originY)
    ctx.scale(pxPerMm, pxPerMm)

    for (const item of activePage.items) {
      if (item.deleted) continue
      const isDragged =
        dragStateRef.current.mode === 'item' &&
        dragStateRef.current.pastSlop &&
        dragStateRef.current.itemId === item.instanceId
      const baseX = item.effectiveCenterXMm ?? (item.centerXMm + (item.manualOffsetXMm || 0))
      const baseY = item.effectiveCenterYMm ?? (item.centerYMm + (item.manualOffsetYMm || 0))
      const cx = baseX + (isDragged ? dragStateRef.current.offsetMmX : 0)
      const cy = baseY + (isDragged ? dragStateRef.current.offsetMmY : 0)
      const iw = item.printedWidthMm
      const ih = item.printedHeightMm
      const baseD = item.printedBaseDiameterMm ?? 0
      const stemW = item.stemPrintedWidthMm && item.stemPrintedWidthMm > 0 ? item.stemPrintedWidthMm : iw
      const stemH = item.stemPrintedHeightMm && item.stemPrintedHeightMm > 0 ? item.stemPrintedHeightMm : ih
      const baseCoversOuter = baseD > 0.01 && baseD >= Math.max(stemW, stemH) - 0.01
      const baseBleed = baseCoversOuter ? bleed : 0
      const stemBleed = baseCoversOuter ? 0 : bleed

      if (baseD > 0.01) {
        const baseR = baseD * 0.5 + baseBleed
        ctx.save()
        ctx.fillStyle = argbToCss(eyeBase.colorArgb)
        ctx.beginPath()
        ctx.arc(cx, cy, baseR, 0, Math.PI * 2)
        ctx.fill()

        if (eyeBase.softRimShadowEnabled && eyeBase.softRimShadowStrength > 0.005) {
          const su = eyeBase.softRimShadowColorArgb >>> 0
          const sr = (su >>> 16) & 0xff
          const sg = (su >>> 8) & 0xff
          const sb = su & 0xff
          const strength = Math.min(0.85, Math.max(0, eyeBase.softRimShadowStrength))
          const grad = ctx.createRadialGradient(cx, cy, baseR * 0.66, cx, cy, baseR)
          grad.addColorStop(0, `rgba(${sr},${sg},${sb},0)`)
          grad.addColorStop(0.65, `rgba(${sr},${sg},${sb},${(strength * 0.45).toFixed(3)})`)
          grad.addColorStop(1, `rgba(${sr},${sg},${sb},${strength.toFixed(3)})`)
          ctx.fillStyle = grad
          ctx.beginPath()
          ctx.arc(cx, cy, baseR, 0, Math.PI * 2)
          ctx.fill()

          ctx.strokeStyle = `rgba(${sr},${sg},${sb},${(strength * 0.55).toFixed(3)})`
          ctx.lineWidth = 0.09
          ctx.beginPath()
          ctx.arc(cx, cy, baseR, 0, Math.PI * 2)
          ctx.stroke()
        }

        if (eyeBase.stemGuideEnabled && stemW > 0.4 && stemH > 0.4) {
          ctx.strokeStyle = argbToCss(eyeBase.stemGuideColorArgb)
          ctx.lineWidth = 0.14
          if (eyeBase.stemGuideStyle === 'DASHED') ctx.setLineDash([1.0, 0.9])
          ctx.beginPath()
          ctx.ellipse(cx, cy, stemW * 0.5, stemH * 0.5, 0, 0, Math.PI * 2)
          ctx.stroke()
        }
        ctx.restore()
      }

      const asset = assetMap.get(item.assetId)
      const imgUrl = asset ? (item.isRightEyeInPair && asset.rightRenderUrl ? asset.rightRenderUrl : asset.leftRenderUrl) : null
      const imgEl = imgUrl ? imgCacheRef.current.get(imgUrl) : undefined

      if (imgEl && imgEl.complete && imgEl.naturalWidth > 0) {
        const hw = stemW * 0.5 + stemBleed
        const hh = stemH * 0.5 + stemBleed
        ctx.save()
        ctx.imageSmoothingEnabled = true
        ctx.imageSmoothingQuality = 'high'
        ctx.translate(cx, cy)
        if (item.rotationDeg) ctx.rotate((item.rotationDeg * Math.PI) / 180)
        if (item.mirrorHorizontal) ctx.scale(-1, 1)
        ctx.drawImage(imgEl, -hw, -hh, hw * 2, hh * 2)
        ctx.restore()
      } else {
        ctx.fillStyle = 'rgba(59,130,246,0.22)'
        ctx.beginPath()
        ctx.ellipse(cx, cy, stemW * 0.5, stemH * 0.5, 0, 0, Math.PI * 2)
        ctx.fill()
      }

      if (guides.cutCircleEnabled) {
        ctx.save()
        ctx.strokeStyle = argbToCss(guides.cutCircleColorArgb)
        ctx.lineWidth = Math.max(0.12, guides.cutCircleStrokeMm || 0.18)
        if (guides.cutCircleStyle === 'DASHED') ctx.setLineDash([1.6, 1.3])
        ctx.beginPath()
        ctx.ellipse(cx, cy, iw * 0.5, ih * 0.5, 0, 0, Math.PI * 2)
        ctx.stroke()
        ctx.restore()
      }

      if (guides.irisGuideEnabled) {
        ctx.save()
        ctx.strokeStyle = argbToCss(guides.irisGuideColorArgb)
        ctx.lineWidth = 0.14
        ctx.setLineDash([1.1, 1.1])
        ctx.beginPath()
        ctx.ellipse(cx, cy, stemW * 0.5 * item.irisRatio, stemH * 0.5 * item.irisRatio, 0, 0, Math.PI * 2)
        ctx.stroke()
        ctx.restore()
      }

      if (guides.crosshairEnabled) {
        const arm = Math.min(iw, ih) * 0.16
        ctx.strokeStyle = argbToCss(guides.cutCircleColorArgb)
        ctx.lineWidth = 0.12
        ctx.beginPath()
        ctx.moveTo(cx - arm, cy)
        ctx.lineTo(cx + arm, cy)
        ctx.moveTo(cx, cy - arm)
        ctx.lineTo(cx, cy + arm)
        ctx.stroke()
      }

      if (guides.labelEnabled && item.label) {
        ctx.fillStyle = labelColor
        ctx.font = '500 2.15px "JetBrains Mono", "Microsoft YaHei UI", sans-serif'
        ctx.textAlign = 'center'
        ctx.textBaseline = 'alphabetic'
        ctx.fillText(item.label, cx, cy + ih * 0.5 + bleed + 2.5)
      }
    }

    // Reserved blank-zone size labels (draggable on canvas)
    const zoneCfg = config.zoneLabel
    const zoneLabels = activePage.zoneLabels ?? []
    if (zoneCfg?.enabled && zoneLabels.length > 0) {
      const fontSizeMm = Math.min(72, Math.max(8, zoneCfg.fontSizePt || 18)) * (25.4 / 72)
      const labelCss = argbToCss(zoneCfg.colorArgb ?? -14799557)
      ctx.save()
      ctx.font = `${zoneCfg.bold !== false ? '700' : '500'} ${fontSizeMm.toFixed(2)}px "Microsoft YaHei UI", "PingFang SC", sans-serif`
      ctx.textAlign = 'center'
      ctx.textBaseline = 'middle'

      for (const lbl of zoneLabels) {
        if (lbl.boxWidthMm > 0.5 && lbl.boxHeightMm > 0.5) {
          ctx.save()
          ctx.strokeStyle = zoneCfg.showDividerLine ? 'rgba(100,116,139,0.42)' : 'rgba(99,102,241,0.18)'
          ctx.lineWidth = Math.max(0.18, 0.7 / Math.max(0.5, pxPerMm))
          ctx.setLineDash([1.6, 1.2])
          ctx.strokeRect(lbl.boxLeftMm, lbl.boxTopMm, lbl.boxWidthMm, lbl.boxHeightMm)
          ctx.restore()
        }

        const isDraggingThis =
          dragStateRef.current.mode === 'zoneLabel' &&
          dragStateRef.current.pastSlop &&
          dragStateRef.current.zoneKey === lbl.zoneKey
        const baseX = lbl.effectiveCenterXMm ?? (lbl.centerXMm + (lbl.manualOffsetXMm || 0))
        const baseY = lbl.effectiveCenterYMm ?? (lbl.centerYMm + (lbl.manualOffsetYMm || 0))
        const drawX = baseX + (isDraggingThis ? dragStateRef.current.offsetMmX : 0)
        const drawY = baseY + (isDraggingThis ? dragStateRef.current.offsetMmY : 0)

        if (isDraggingThis || hoverZoneKeyRef.current === lbl.zoneKey) {
          const textW = Math.max(fontSizeMm * 1.15, ctx.measureText(lbl.text).width + fontSizeMm * 0.45)
          const textH = fontSizeMm * 1.35
          ctx.save()
          ctx.fillStyle = isDraggingThis ? 'rgba(56,189,248,0.16)' : 'rgba(99,102,241,0.10)'
          ctx.strokeStyle = isDraggingThis ? '#0ea5e9' : 'rgba(99,102,241,0.58)'
          ctx.lineWidth = Math.max(0.22, 1.1 / Math.max(0.5, pxPerMm))
          ctx.setLineDash([1.4, 1.0])
          ctx.fillRect(drawX - textW * 0.5, drawY - textH * 0.5, textW, textH)
          ctx.strokeRect(drawX - textW * 0.5, drawY - textH * 0.5, textW, textH)
          ctx.restore()
        }

        ctx.fillStyle = labelCss
        ctx.fillText(lbl.text, drawX, drawY)
      }
      ctx.restore()
    }

    // 50mm color calibration strip
    if (guides.colorCalibrationBarEnabled) {
      const bottomM = Math.max(0, margins.bottom)
      const swW = 5.2
      const gap = 1.1
      const swH = bottomM >= 5.5 ? 3.5 : Math.min(3.2, Math.max(1.1, bottomM * 0.52))
      const totalW = CALIBRATION_COLORS.length * swW + (CALIBRATION_COLORS.length - 1) * gap
      const startX = (activePage.widthMm - totalW) * 0.5
      const barY =
        bottomM >= 5.5
          ? activePage.heightMm - Math.min(7.5, bottomM * 0.5 + swH * 0.5)
          : activePage.heightMm - Math.max(swH + 0.35, bottomM * 0.5 + swH * 0.5)
      for (let i = 0; i < CALIBRATION_COLORS.length; i++) {
        ctx.fillStyle = CALIBRATION_COLORS[i]
        ctx.fillRect(startX + i * (swW + gap), barY, swW, swH)
      }
    }
    ctx.restore()

    // Hover & Selection outlines
    const hoverId = hoverIdRef.current
    if (hoverId && hoverId !== selectedInstanceId) {
      const hov = activePage.items.find((i) => i.instanceId === hoverId && !i.deleted)
      if (hov) {
        const hx = hov.effectiveCenterXMm ?? (hov.centerXMm + (hov.manualOffsetXMm || 0))
        const hy = hov.effectiveCenterYMm ?? (hov.centerYMm + (hov.manualOffsetYMm || 0))
        const cx = originX + hx * pxPerMm
        const cy = originY + hy * pxPerMm
        const sw = hov.printedWidthMm * pxPerMm * 1.08
        const sh = hov.printedHeightMm * pxPerMm * 1.08
        ctx.strokeStyle = 'rgba(99,102,241,0.58)'
        ctx.lineWidth = 1.6
        ctx.beginPath()
        ctx.ellipse(cx, cy, sw * 0.5, sh * 0.5, 0, 0, Math.PI * 2)
        ctx.stroke()
      }
    }

    if (selectedInstanceId) {
      const sel = activePage.items.find((i) => i.instanceId === selectedInstanceId && !i.deleted)
      if (sel) {
        const isDragged =
          dragStateRef.current.mode === 'item' &&
          dragStateRef.current.pastSlop &&
          dragStateRef.current.itemId === sel.instanceId
        const sx = sel.effectiveCenterXMm ?? (sel.centerXMm + (sel.manualOffsetXMm || 0))
        const sy = sel.effectiveCenterYMm ?? (sel.centerYMm + (sel.manualOffsetYMm || 0))
        const cx = originX + (sx + (isDragged ? dragStateRef.current.offsetMmX : 0)) * pxPerMm
        const cy = originY + (sy + (isDragged ? dragStateRef.current.offsetMmY : 0)) * pxPerMm
        const sw = sel.printedWidthMm * pxPerMm * 1.12
        const sh = sel.printedHeightMm * pxPerMm * 1.12
        ctx.save()
        ctx.shadowColor = uiStyle === 'CLAUDE_CODE' ? 'rgba(217,119,87,0.75)' : 'rgba(56,189,248,0.85)'
        ctx.shadowBlur = 8
        ctx.strokeStyle = uiStyle === 'CLAUDE_CODE' ? '#d97757' : '#0ea5e9'
        ctx.lineWidth = 2.2
        ctx.beginPath()
        ctx.ellipse(cx, cy, sw * 0.5, sh * 0.5, 0, 0, Math.PI * 2)
        ctx.stroke()
        ctx.restore()
      }
    }

    // Physical Top & Left Rulers
    ctx.fillStyle = effectiveDark ? 'rgba(18,20,26,0.92)' : 'rgba(250,250,252,0.92)'
    ctx.fillRect(0, 0, w, rulerSize)
    ctx.fillRect(0, 0, rulerSize, h)
    ctx.strokeStyle = effectiveDark ? 'rgba(255,255,255,0.10)' : 'rgba(0,0,0,0.08)'
    ctx.lineWidth = 1
    ctx.beginPath()
    ctx.moveTo(0, rulerSize)
    ctx.lineTo(w, rulerSize)
    ctx.moveTo(rulerSize, 0)
    ctx.lineTo(rulerSize, h)
    ctx.stroke()

    const stepMmRuler =
      pxPerMm * 10 >= 30 ? 10 : pxPerMm * 20 >= 30 ? 20 : pxPerMm * 30 >= 30 ? 30 : 50
    ctx.fillStyle = effectiveDark ? '#8a92a4' : '#64748b'
    ctx.strokeStyle = effectiveDark ? '#8a92a4' : '#94a3b8'
    ctx.font = '500 10px "JetBrains Mono", monospace'
    ctx.textAlign = 'left'

    ctx.beginPath()
    for (let mm = 0; mm <= activePage.widthMm; mm += stepMmRuler) {
      const x = originX + mm * pxPerMm
      if (x >= rulerSize && x <= w) {
        ctx.moveTo(x, rulerSize * 0.58)
        ctx.lineTo(x, rulerSize)
        ctx.fillText(formatRulerUnit(mm, config.displayUnit), x + 3, rulerSize * 0.46)
      }
    }
    for (let mm = 0; mm <= activePage.heightMm; mm += stepMmRuler) {
      const y = originY + mm * pxPerMm
      if (y >= rulerSize && y <= h) {
        ctx.moveTo(rulerSize * 0.58, y)
        ctx.lineTo(rulerSize, y)
        ctx.fillText(formatRulerUnit(mm, config.displayUnit), 2, y + 10)
      }
    }
    ctx.stroke()
    ctx.restore()
  }, [page, assets, config, selectedInstanceId, showSnapGrid, effectiveDark, uiStyle, renderTick])

  useEffect(() => {
    const id = requestAnimationFrame(drawCanvas)
    return () => cancelAnimationFrame(id)
  }, [drawCanvas])

  useEffect(() => {
    const el = containerRef.current
    if (!el) return
    let rafId = 0
    const ro = new ResizeObserver(() => {
      if (rafId) cancelAnimationFrame(rafId)
      rafId = requestAnimationFrame(() => {
        rafId = 0
        drawCanvas()
      })
    })
    ro.observe(el)
    return () => {
      if (rafId) cancelAnimationFrame(rafId)
      ro.disconnect()
    }
  }, [drawCanvas])

  const clampPan = (rawX: number, rawY: number, z: number) => {
    const { basePxPerMm, w, h } = metricsRef.current
    const sw = (page?.widthMm ?? 210) * basePxPerMm * z
    const sh = (page?.heightMm ?? 297) * basePxPerMm * z
    const maxX = Math.max(180, sw * 0.58 + w * 0.35)
    const maxY = Math.max(180, sh * 0.58 + h * 0.35)
    panRef.current = {
      x: Math.min(maxX, Math.max(-maxX, rawX)),
      y: Math.min(maxY, Math.max(-maxY, rawY)),
    }
  }

  const applyFocalZoom = (fx: number, fy: number, rawTargetZoom: number) => {
    const { w, h } = metricsRef.current
    const curZ = Math.max(0.01, zoomRef.current)
    const nextZ = Math.min(8.0, Math.max(0.35, rawTargetZoom))
    const cx = w * 0.5
    const cy = h * 0.5
    const ratio = nextZ / curZ
    const rx = fx - cx - (fx - (cx + panRef.current.x)) * ratio
    const ry = fy - cy - (fy - (cy + panRef.current.y)) * ratio
    zoomRef.current = nextZ
    clampPan(rx, ry, nextZ)
    const pct = Math.round(nextZ * 100)
    setZoomPct(pct)
    sendCmd('setZoomPercent', { value: pct })
    requestAnimationFrame(drawCanvas)
  }

  const fitToWindow = () => {
    zoomRef.current = 1
    panRef.current = { x: 0, y: 0 }
    setZoomPct(100)
    sendCmd('setZoomPercent', { value: 100 })
    requestAnimationFrame(drawCanvas)
  }

  const hitTestZoneLabel = (clientX: number, clientY: number): PageZoneLabelItem | null => {
    const canvas = canvasRef.current
    const zoneCfg = config.zoneLabel
    const labels = page?.zoneLabels
    if (!canvas || !page || !zoneCfg?.enabled || !labels || labels.length === 0) return null
    const rect = canvas.getBoundingClientRect()
    const px = clientX - rect.left
    const py = clientY - rect.top
    const { originX, originY, pxPerMm } = metricsRef.current
    if (pxPerMm < 0.01) return null
    const mmX = (px - originX) / pxPerMm
    const mmY = (py - originY) / pxPerMm
    const fontMm = Math.min(72, Math.max(8, zoneCfg.fontSizePt || 18)) * (25.4 / 72)

    for (let i = labels.length - 1; i >= 0; i--) {
      const lbl = labels[i]
      const cx = lbl.effectiveCenterXMm ?? (lbl.centerXMm + (lbl.manualOffsetXMm || 0))
      const cy = lbl.effectiveCenterYMm ?? (lbl.centerYMm + (lbl.manualOffsetYMm || 0))
      const halfW = Math.max(fontMm * 0.9, lbl.text.length * fontMm * 0.42 + 2.5)
      const halfH = Math.max(fontMm * 0.85, 4.5)
      if (Math.abs(mmX - cx) <= halfW && Math.abs(mmY - cy) <= halfH) return lbl
    }
    return null
  }

  const hitTestItem = (clientX: number, clientY: number): PlacedEyeItem | null => {
    const canvas = canvasRef.current
    if (!canvas || !page) return null
    const rect = canvas.getBoundingClientRect()
    const px = clientX - rect.left
    const py = clientY - rect.top
    const { originX, originY, pxPerMm } = metricsRef.current
    if (pxPerMm < 0.01) return null
    const mmX = (px - originX) / pxPerMm
    const mmY = (py - originY) / pxPerMm
    for (let i = page.items.length - 1; i >= 0; i--) {
      const it = page.items[i]
      if (it.deleted) continue
      const ex = it.effectiveCenterXMm ?? (it.centerXMm + (it.manualOffsetXMm || 0))
      const ey = it.effectiveCenterYMm ?? (it.centerYMm + (it.manualOffsetYMm || 0))
      const dx = mmX - ex
      const dy = mmY - ey
      if (Math.hypot(dx, dy) <= it.printedWidthMm * 0.62) return it
    }
    return null
  }

  const onWheel = (e: React.WheelEvent<HTMLCanvasElement>) => {
    const rect = e.currentTarget.getBoundingClientRect()
    const factor = e.deltaY < 0 ? 1.12 : 1 / 1.12
    applyFocalZoom(e.clientX - rect.left, e.clientY - rect.top, zoomRef.current * factor)
  }

  const onPointerDown = (e: React.PointerEvent<HTMLCanvasElement>) => {
    setContextMenu(null)
    e.currentTarget.focus()
    if (e.button === 2) {
      const hit = hitTestItem(e.clientX, e.clientY)
      sendCmd('selectPlacedItem', { instanceId: hit?.instanceId ?? null })
      if (hit) {
        const rect = containerRef.current?.getBoundingClientRect()
        setContextMenu({
          x: e.clientX - (rect?.left ?? 0),
          y: e.clientY - (rect?.top ?? 0),
          instanceId: hit.instanceId,
        })
      }
      return
    }

    const hitZone = e.button === 1 ? null : hitTestZoneLabel(e.clientX, e.clientY)
    const hit = e.button === 1 || hitZone ? null : hitTestItem(e.clientX, e.clientY)
    dragStateRef.current = {
      mode: hitZone ? 'zoneLabel' : hit ? 'item' : 'pan',
      pastSlop: false,
      downX: e.clientX,
      downY: e.clientY,
      lastX: e.clientX,
      lastY: e.clientY,
      itemId: hit?.instanceId ?? null,
      zoneKey: hitZone?.zoneKey ?? null,
      offsetMmX: 0,
      offsetMmY: 0,
    }
    if (hit) sendCmd('selectPlacedItem', { instanceId: hit.instanceId })
    e.currentTarget.setPointerCapture(e.pointerId)
  }

  const onPointerMove = (e: React.PointerEvent<HTMLCanvasElement>) => {
    const ds = dragStateRef.current
    if (ds.mode === 'none') {
      const hoveredZone = hitTestZoneLabel(e.clientX, e.clientY)?.zoneKey ?? null
      const hovered = hoveredZone ? null : (hitTestItem(e.clientX, e.clientY)?.instanceId ?? null)
      if (hovered !== hoverIdRef.current || hoveredZone !== hoverZoneKeyRef.current) {
        hoverIdRef.current = hovered
        hoverZoneKeyRef.current = hoveredZone
        if (canvasRef.current) {
          canvasRef.current.style.cursor = hoveredZone ? 'move' : ''
        }
        requestAnimationFrame(drawCanvas)
      }
      return
    }

    const dx = e.clientX - ds.lastX
    const dy = e.clientY - ds.lastY
    ds.lastX = e.clientX
    ds.lastY = e.clientY

    if (!ds.pastSlop) {
      if (Math.hypot(e.clientX - ds.downX, e.clientY - ds.downY) < 5) return
      ds.pastSlop = true
    }

    if (ds.mode === 'pan') {
      clampPan(panRef.current.x + dx, panRef.current.y + dy, zoomRef.current)
      requestAnimationFrame(drawCanvas)
    } else if ((ds.mode === 'item' || ds.mode === 'zoneLabel') && metricsRef.current.pxPerMm > 0.01) {
      ds.offsetMmX += dx / metricsRef.current.pxPerMm
      ds.offsetMmY += dy / metricsRef.current.pxPerMm
      requestAnimationFrame(drawCanvas)
    }
  }

  const onPointerUp = (e: React.PointerEvent<HTMLCanvasElement>) => {
    if (e.currentTarget.hasPointerCapture(e.pointerId)) {
      e.currentTarget.releasePointerCapture(e.pointerId)
    }
    const ds = dragStateRef.current
    if (ds.pastSlop && ds.mode === 'zoneLabel' && ds.zoneKey) {
      if (Math.abs(ds.offsetMmX) > 0.001 || Math.abs(ds.offsetMmY) > 0.001) {
        sendCmd('nudgeZoneLabel', {
          zoneKey: ds.zoneKey,
          dxMm: ds.offsetMmX,
          dyMm: ds.offsetMmY,
        })
      }
    } else if (ds.pastSlop && ds.mode === 'item' && ds.itemId) {
      if (Math.abs(ds.offsetMmX) > 0.001 || Math.abs(ds.offsetMmY) > 0.001) {
        sendCmd('nudgePlacedItem', {
          instanceId: ds.itemId,
          dxMm: ds.offsetMmX,
          dyMm: ds.offsetMmY,
        })
      }
    } else if (!ds.pastSlop && e.button === 0) {
      const now = performance.now()
      const rect = e.currentTarget.getBoundingClientRect()
      const dist = Math.hypot(e.clientX - lastClickRef.current.x, e.clientY - lastClickRef.current.y)
      if (now - lastClickRef.current.time < 320 && dist < 16) {
        lastClickRef.current.time = 0
        if (zoomRef.current > 1.35) fitToWindow()
        else applyFocalZoom(e.clientX - rect.left, e.clientY - rect.top, 2.25)
      } else {
        lastClickRef.current = { time: now, x: e.clientX, y: e.clientY }
        const hit = hitTestItem(e.clientX, e.clientY)
        sendCmd('selectPlacedItem', { instanceId: hit?.instanceId ?? null })
      }
    }

    dragStateRef.current = {
      mode: 'none',
      pastSlop: false,
      downX: 0,
      downY: 0,
      lastX: 0,
      lastY: 0,
      itemId: null,
      zoneKey: null,
      offsetMmX: 0,
      offsetMmY: 0,
    }
    requestAnimationFrame(drawCanvas)
  }

  const onKeyDown = (e: React.KeyboardEvent<HTMLCanvasElement>) => {
    if (!selectedInstanceId) return
    const step = e.shiftKey ? 1.0 : 0.1
    if (e.key === 'ArrowLeft') { e.preventDefault(); sendCmd('nudgePlacedItem', { instanceId: selectedInstanceId, dxMm: -step, dyMm: 0 }) }
    else if (e.key === 'ArrowRight') { e.preventDefault(); sendCmd('nudgePlacedItem', { instanceId: selectedInstanceId, dxMm: step, dyMm: 0 }) }
    else if (e.key === 'ArrowUp') { e.preventDefault(); sendCmd('nudgePlacedItem', { instanceId: selectedInstanceId, dxMm: 0, dyMm: -step }) }
    else if (e.key === 'ArrowDown') { e.preventDefault(); sendCmd('nudgePlacedItem', { instanceId: selectedInstanceId, dxMm: 0, dyMm: step }) }
    else if (e.key === 'Delete' || e.key === 'Backspace') { e.preventDefault(); sendCmd('deletePlacedItem', { instanceId: selectedInstanceId }) }
  }

  return (
    <div
      ref={containerRef}
      className="relative h-full w-full overflow-hidden"
      onClick={() => contextMenu && setContextMenu(null)}
    >
      <canvas
        ref={canvasRef}
        tabIndex={0}
        onWheel={onWheel}
        onPointerDown={onPointerDown}
        onPointerMove={onPointerMove}
        onPointerUp={onPointerUp}
        onContextMenu={(e) => e.preventDefault()}
        onKeyDown={onKeyDown}
        className="h-full w-full cursor-grab outline-none active:cursor-grabbing"
      />

      {/* Top-Left Live Plan Summary Floating Capsule */}
      <div
        title={currentPlanSummary}
        className="dock-frosted font-mono-num pointer-events-none absolute top-8 left-8 max-w-[calc(100%-40px)] truncate rounded-full px-3 py-0.5 text-[10.5px] font-medium"
        style={{ color: 'var(--text-secondary)' }}
      >
        {currentPlanSummary}
      </div>

      {/* Bottom-Center Floating Capsule Toolbar (Compact & Never Clips) */}
      <motion.div
        initial={{ opacity: 0, y: 8 }}
        animate={{ opacity: 1, y: 0 }}
        className="dock-frosted absolute bottom-3 left-1/2 flex max-w-[calc(100%-10px)] -translate-x-1/2 items-center gap-0.5 whitespace-nowrap rounded-full px-1.5 py-1"
      >
        <button
          type="button"
          disabled={!hasMultiplePages}
          onClick={() => sendCmd('prevPage')}
          title="上一页"
          className="flex h-6 w-5 shrink-0 cursor-pointer items-center justify-center rounded-full hover:bg-black/10 disabled:opacity-35"
          style={{ color: 'var(--text-primary)' }}
        >
          <ChevronLeft className="h-3.5 w-3.5" />
        </button>
        <span
          title={currentPageLabel}
          className="font-mono-num px-0.5 text-[10.5px] font-medium"
          style={{ color: 'var(--text-primary)' }}
        >
          {currentPageLabel.replace('第 ', '').replace(' 页', '').replace(/\s+/g, '')}
        </span>
        <button
          type="button"
          disabled={!hasMultiplePages}
          onClick={() => sendCmd('nextPage')}
          title="下一页"
          className="flex h-6 w-5 shrink-0 cursor-pointer items-center justify-center rounded-full hover:bg-black/10 disabled:opacity-35"
          style={{ color: 'var(--text-primary)' }}
        >
          <ChevronRight className="h-3.5 w-3.5" />
        </button>

        <div className="mx-0.5 h-3.5 w-px shrink-0" style={{ background: 'var(--border-strong)' }} />

        <button
          type="button"
          onClick={() => sendCmd('setShowSnapGrid', { value: !showSnapGrid })}
          title="切换参考对齐网格"
          className="flex h-6 shrink-0 cursor-pointer items-center gap-1 rounded-full px-1.5 text-[10.5px] font-medium transition-colors"
          style={{
            background: showSnapGrid ? 'var(--accent-soft)' : 'transparent',
            color: showSnapGrid ? 'var(--accent-soft-fg)' : 'var(--text-secondary)',
          }}
        >
          <Grid className="h-3 w-3" />
          <span className="hidden xl:inline">网格</span>
        </button>

        <button
          type="button"
          onClick={() => applyFocalZoom(metricsRef.current.w * 0.5, metricsRef.current.h * 0.5, zoomRef.current * 0.85)}
          title="缩小"
          className="flex h-6 w-5 shrink-0 cursor-pointer items-center justify-center rounded-full hover:bg-black/10"
          style={{ color: 'var(--text-secondary)' }}
        >
          <ZoomOut className="h-3 w-3" />
        </button>
        <span className="font-mono-num w-8 shrink-0 text-center text-[10.5px] font-medium" style={{ color: 'var(--text-primary)' }}>
          {zoomPct}%
        </span>
        <button
          type="button"
          onClick={() => applyFocalZoom(metricsRef.current.w * 0.5, metricsRef.current.h * 0.5, zoomRef.current * 1.18)}
          title="放大"
          className="flex h-6 w-5 shrink-0 cursor-pointer items-center justify-center rounded-full hover:bg-black/10"
          style={{ color: 'var(--text-secondary)' }}
        >
          <ZoomIn className="h-3 w-3" />
        </button>
        <button
          type="button"
          onClick={fitToWindow}
          title="适应窗口"
          className="shrink-0 cursor-pointer rounded-full px-1.5 py-0.5 text-[10.5px] font-medium hover:bg-black/10"
          style={{ color: 'var(--text-secondary)' }}
        >
          适应
        </button>

        <div className="mx-0.5 h-3.5 w-px shrink-0" style={{ background: 'var(--border-strong)' }} />

        <button
          type="button"
          disabled={!canUndo}
          onClick={() => sendCmd('undo')}
          title="撤销 (Ctrl+Z)"
          className="flex h-6 w-5 shrink-0 cursor-pointer items-center justify-center rounded-full hover:bg-black/10 disabled:opacity-35"
          style={{ color: 'var(--text-primary)' }}
        >
          <Undo2 className="h-3 w-3" />
        </button>
        <button
          type="button"
          disabled={!canRedo}
          onClick={() => sendCmd('redo')}
          title="重做 (Ctrl+Y)"
          className="flex h-6 w-5 shrink-0 cursor-pointer items-center justify-center rounded-full hover:bg-black/10 disabled:opacity-35"
          style={{ color: 'var(--text-primary)' }}
        >
          <Redo2 className="h-3 w-3" />
        </button>
        <button
          type="button"
          disabled={!hasAssets}
          onClick={() => sendCmd('relayout')}
          title="一键重排整页 (F5)"
          className="ml-0.5 flex shrink-0 cursor-pointer items-center gap-1 rounded-full px-2 py-0.5 text-[10.5px] font-semibold transition-opacity hover:opacity-90 disabled:opacity-40"
          style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
        >
          <RefreshCw className="h-3 w-3" />
          <span>重排</span>
        </button>
      </motion.div>

      {/* Right-click Item Context Menu */}
      {contextMenu && (
        <div
          className="dock-frosted absolute z-30 min-w-[164px] rounded-xl p-1 shadow-xl"
          style={{
            left: Math.min(contextMenu.x, (metricsRef.current.w || 600) - 180),
            top: Math.min(contextMenu.y, (metricsRef.current.h || 600) - 120),
          }}
        >
          <button
            type="button"
            onClick={() => {
              sendCmd('replacePlacedItemWithSelected', { instanceId: contextMenu.instanceId })
              setContextMenu(null)
            }}
            className="flex w-full cursor-pointer items-center rounded-lg px-3 py-1.5 text-left text-xs hover:bg-black/10"
            style={{ color: 'var(--text-primary)' }}
          >
            替换为左侧选中眼珠
          </button>
          <button
            type="button"
            onClick={() => {
              sendCmd('resetPlacedItemOffset', { instanceId: contextMenu.instanceId })
              setContextMenu(null)
            }}
            className="flex w-full cursor-pointer items-center rounded-lg px-3 py-1.5 text-left text-xs hover:bg-black/10"
            style={{ color: 'var(--text-primary)' }}
          >
            复位此颗手动偏移
          </button>
          <button
            type="button"
            onClick={() => {
              sendCmd('deletePlacedItem', { instanceId: contextMenu.instanceId })
              setContextMenu(null)
            }}
            className="flex w-full cursor-pointer items-center rounded-lg px-3 py-1.5 text-left text-xs text-red-500 hover:bg-red-500/10"
          >
            删除此颗 (Delete)
          </button>
        </div>
      )}
    </div>
  )
}
