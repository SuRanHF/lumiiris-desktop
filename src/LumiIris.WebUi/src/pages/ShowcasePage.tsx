import React, { useRef, useState } from 'react'
import { motion } from 'motion/react'
import { Image as ImageIcon, Layers, ZoomIn, ZoomOut } from 'lucide-react'
import { sendCmd } from '../bridge'
import { usePanelDimensions } from '../panelLayout'
import { SHELL_MORPH_SPRING } from '../components/TitleBar'
import { NumericSliderRow, PanelResizeHandle, PanelSection, SegmentedControl, ToggleRow } from '../components/UiPrimitives'
import type {
  DesktopUiThemeStyle,
  OutputColorMode,
  ShowcaseStateDto,
  ShowcaseTemplateStyle,
  WatermarkPosition,
} from '../types'

export function ShowcasePage({
  showcase,
  hasAssets,
  colorMode,
  uiStyle,
}: {
  showcase: ShowcaseStateDto
  hasAssets: boolean
  colorMode: OutputColorMode
  uiStyle: DesktopUiThemeStyle
}) {
  const sc = showcase.config
  const viewportRef = useRef<HTMLDivElement>(null)
  const [zoom, setZoom] = useState(1)
  const [pan, setPan] = useState({ x: 0, y: 0 })
  const dragRef = useRef<{ active: boolean; lx: number; ly: number }>({ active: false, lx: 0, ly: 0 })
  const isCodex = uiStyle === 'CODEX'
  const isAntigravity = uiStyle === 'ANTIGRAVITY'
  const { dims, rightScale, setPanelDimensions, resetPanelDimension } = usePanelDimensions()

  const expWKey = sc.exportWidthPx < 3000 ? '2400' : sc.exportWidthPx < 4200 ? '3600' : '4800'

  return (
    <div
      className={
        isAntigravity
          ? 'grid h-full min-h-0 px-2 pb-1 overflow-hidden'
          : 'grid h-full min-h-0 overflow-hidden'
      }
      style={{
        background: isAntigravity ? 'transparent' : 'var(--stage-bg)',
        gridTemplateColumns: `1fr ${isAntigravity ? 8 : 5}px ${dims.rightWidth}px`,
      }}
    >
      {/* Left Artboard Viewport (stationary for crisp preview) */}
      <div
        className={`flex min-h-0 flex-col overflow-hidden ${isAntigravity ? 'antigravity-island' : ''}`}
        style={{ borderRadius: isAntigravity ? 12 : 0 }}
      >
        <div
          className="flex shrink-0 items-center justify-between gap-3 px-4 py-2.5"
          style={{ borderBottom: isCodex ? 'none' : '1px solid var(--border-subtle)' }}
        >
          <div className="flex min-w-0 items-center gap-2.5">
            <span className="font-display text-[13.5px] font-semibold">展示色卡实时预览</span>
            <span
              className="font-mono-num truncate rounded-full px-2.5 py-0.5 text-[10.5px]"
              style={{ background: 'var(--surface-muted)', color: 'var(--text-secondary)' }}
            >
              {showcase.planSummary}
            </span>
          </div>
          <div className="flex shrink-0 items-center gap-2">
            <button
              type="button"
              disabled={!hasAssets}
              onClick={() => sendCmd('exportShowcasePsd')}
              className="flex cursor-pointer items-center gap-1.5 px-3 py-1.5 text-xs font-medium transition-opacity hover:opacity-90 disabled:opacity-40"
              style={{
                background: 'var(--surface-muted)',
                color: 'var(--text-primary)',
                border: '1px solid var(--border-subtle)',
                borderRadius: isCodex ? '9999px' : 'var(--radius-control)',
              }}
            >
              <Layers className="h-3.5 w-3.5" />
              <span>导出色卡 PSD</span>
            </button>
            <button
              type="button"
              disabled={!hasAssets}
              onClick={() => sendCmd('exportShowcasePng')}
              className="flex cursor-pointer items-center gap-1.5 px-3.5 py-1.5 text-xs font-semibold transition-opacity hover:opacity-90 disabled:opacity-40"
              style={{
                background: 'var(--accent)',
                color: 'var(--accent-fg)',
                borderRadius: isCodex ? '9999px' : 'var(--radius-control)',
              }}
            >
              <ImageIcon className="h-3.5 w-3.5" />
              <span>导出超清展示图 (PNG)</span>
            </button>
          </div>
        </div>

        <div
          ref={viewportRef}
          onWheel={(e) => {
            const factor = e.deltaY < 0 ? 1.12 : 1 / 1.12
            setZoom((z) => Math.min(4, Math.max(0.25, Number((z * factor).toFixed(2)))))
          }}
          onPointerDown={(e) => {
            if (e.button !== 0 && e.button !== 1) return
            dragRef.current = { active: true, lx: e.clientX, ly: e.clientY }
            e.currentTarget.setPointerCapture(e.pointerId)
          }}
          onPointerMove={(e) => {
            if (!dragRef.current.active) return
            const dx = e.clientX - dragRef.current.lx
            const dy = e.clientY - dragRef.current.ly
            dragRef.current.lx = e.clientX
            dragRef.current.ly = e.clientY
            setPan((p) => ({ x: p.x + dx, y: p.y + dy }))
          }}
          onPointerUp={(e) => {
            dragRef.current.active = false
            if (e.currentTarget.hasPointerCapture(e.pointerId)) e.currentTarget.releasePointerCapture(e.pointerId)
          }}
          className="relative flex min-h-0 flex-1 cursor-grab items-center justify-center overflow-hidden active:cursor-grabbing"
          style={{ background: 'var(--canvas-bg)' }}
        >
          <img
            src={showcase.previewUrl}
            alt="展示色卡预览"
            draggable={false}
            className="max-h-[84%] max-w-[88%] rounded-xl object-contain shadow-2xl transition-transform duration-75"
            style={{
              transform: `translate(${pan.x}px, ${pan.y}px) scale(${zoom})`,
            }}
          />

          <div className="dock-frosted absolute bottom-4 left-1/2 flex -translate-x-1/2 items-center gap-1 rounded-full px-3 py-1.5">
            <button
              type="button"
              onClick={() => setZoom((z) => Math.max(0.25, Number((z / 1.2).toFixed(2))))}
              className="flex h-7 w-7 cursor-pointer items-center justify-center rounded-full hover:bg-black/10"
            >
              <ZoomOut className="h-3.5 w-3.5" />
            </button>
            <span className="font-mono-num w-11 text-center text-[11.5px] font-medium">
              {Math.round(zoom * 100)}%
            </span>
            <button
              type="button"
              onClick={() => setZoom((z) => Math.min(4, Number((z * 1.2).toFixed(2))))}
              className="flex h-7 w-7 cursor-pointer items-center justify-center rounded-full hover:bg-black/10"
            >
              <ZoomIn className="h-3.5 w-3.5" />
            </button>
            <div className="mx-1 h-4 w-px" style={{ background: 'var(--border-strong)' }} />
            <button
              type="button"
              onClick={() => { setZoom(1.35); setPan({ x: 0, y: 0 }) }}
              className="cursor-pointer rounded-full px-2 py-1 text-[11px] hover:bg-black/10"
            >
              适宽
            </button>
            <button
              type="button"
              onClick={() => { setZoom(1); setPan({ x: 0, y: 0 }) }}
              className="cursor-pointer rounded-full px-2 py-1 text-[11px] hover:bg-black/10"
            >
              全览
            </button>
          </div>
        </div>
      </div>

      <PanelResizeHandle
        orientation="vertical"
        reverse
        onResizeDelta={(dx) => setPanelDimensions({ rightWidth: dims.rightWidth + dx })}
        onReset={() => resetPanelDimension('rightWidth')}
        title="拖动调整右侧参数栏宽度与字号（双击恢复默认）"
      />

      {/* Right Showcase Controls */}
      <motion.aside
        data-panel-scale="true"
        layout="position"
        transition={SHELL_MORPH_SPRING}
        className={`min-h-0 space-y-2.5 overflow-y-auto p-3 ${isAntigravity ? 'antigravity-island' : ''}`}
        style={
          isAntigravity
            ? { borderRadius: 12, willChange: 'transform', ['--p-scale' as string]: rightScale.toFixed(3) }
            : {
                background: isCodex || uiStyle === 'CLAUDE_CODE' ? 'var(--stage-bg)' : 'var(--sidebar-bg)',
                borderLeft: isCodex ? 'none' : '1px solid var(--border-subtle)',
                borderRadius: 0,
                willChange: 'transform',
                ['--p-scale' as string]: rightScale.toFixed(3),
              }
        }
      >
        <PanelSection title="色卡版式风格" uiStyle={uiStyle}>
          <SegmentedControl<ShowcaseTemplateStyle>
            layoutId="sc-tpl-seg"
            size="xs"
            uiStyle={uiStyle}
            value={sc.templateStyle}
            onChange={(v) => sendCmd('updateShowcaseConfig', { templateStyle: v })}
            options={[
              { value: 'GRID_CARD', label: '九宫格' },
              { value: 'COLOR_CHART', label: '色号图鉴' },
              { value: 'DETAIL_LONG', label: '详情长图' },
            ]}
          />
          {sc.templateStyle !== 'DETAIL_LONG' && (
            <NumericSliderRow
              label="每行列数"
              value={sc.columns}
              min={1}
              max={6}
              step={1}
              decimals={0}
              onChange={(v) => sendCmd('updateShowcaseConfig', { columns: Math.round(v) })}
            />
          )}
          <SegmentedControl
            layoutId="sc-w-seg"
            size="xs"
            uiStyle={uiStyle}
            value={expWKey}
            onChange={(v) => sendCmd('updateShowcaseConfig', { exportWidthPx: Number(v) })}
            options={[
              { value: '2400', label: '2400px 高清' },
              { value: '3600', label: '3600px 超清' },
              { value: '4800', label: '4800px 极限' },
            ]}
          />
          <SegmentedControl<OutputColorMode>
            layoutId="sc-cm-seg"
            size="xs"
            uiStyle={uiStyle}
            value={colorMode}
            onChange={(v) => sendCmd('updateShowcaseConfig', { colorMode: v })}
            options={[
              { value: 'RGB', label: 'RGB 鲜艳' },
              { value: 'CMYK', label: 'CMYK 校色' },
            ]}
          />
          <NumericSliderRow
            label="网格间距"
            value={sc.itemSpacingMm}
            min={2}
            max={22}
            step={0.5}
            onChange={(v) => sendCmd('updateShowcaseConfig', { itemSpacingMm: v })}
          />
          <NumericSliderRow
            label="卡片圆角"
            value={sc.cornerRadiusMm}
            min={0}
            max={16}
            step={0.5}
            onChange={(v) => sendCmd('updateShowcaseConfig', { cornerRadiusMm: v })}
          />
          <ToggleRow
            label="卡片柔和投影"
            checked={sc.shadowEnabled}
            onChange={(v) => sendCmd('updateShowcaseConfig', { shadowEnabled: v })}
          />
          <ToggleRow
            label="显示色号角标 (#01)"
            checked={sc.showItemCode}
            onChange={(v) => sendCmd('updateShowcaseConfig', { showItemCode: v })}
          />
          <ToggleRow
            label="显示毫米规格标签"
            checked={sc.showSizeBadge}
            onChange={(v) => sendCmd('updateShowcaseConfig', { showSizeBadge: v })}
          />
        </PanelSection>

        <PanelSection title="文案与展板配色" uiStyle={uiStyle}>
          <input
            type="text"
            placeholder="展示图主标题"
            value={sc.headerTitle}
            onChange={(e) => sendCmd('updateShowcaseConfig', { headerTitle: e.target.value })}
            className="w-full rounded-lg px-2.5 py-1.5 text-xs outline-none"
            style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
          />
          <input
            type="text"
            placeholder="副标题说明文案"
            value={sc.subtitle}
            onChange={(e) => sendCmd('updateShowcaseConfig', { subtitle: e.target.value })}
            className="w-full rounded-lg px-2.5 py-1.5 text-xs outline-none"
            style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
          />
          <div className="flex flex-wrap gap-1.5">
            {[
              { key: 'light', label: '云石白' },
              { key: 'rose', label: '樱花粉' },
              { key: 'mint', label: '冰薄荷' },
              { key: 'dark', label: '暗夜黑' },
            ].map((p) => (
              <button
                key={p.key}
                type="button"
                onClick={() => sendCmd('applyShowcaseThemePreset', { key: p.key })}
                className="cursor-pointer rounded-full px-2.5 py-1 text-[11px] font-medium"
                style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
              >
                {p.label}
              </button>
            ))}
          </div>
          <div className="grid grid-cols-2 gap-2">
            <label className="flex items-center justify-between rounded-lg px-2 py-1 text-[11px]" style={{ border: '1px solid var(--border-subtle)' }}>
              <span>背景色</span>
              <input
                type="color"
                value={showcase.backgroundColorHex}
                onChange={(e) => sendCmd('updateShowcaseConfig', { backgroundColorHex: e.target.value })}
                className="h-5 w-7 cursor-pointer bg-transparent"
              />
            </label>
            <label className="flex items-center justify-between rounded-lg px-2 py-1 text-[11px]" style={{ border: '1px solid var(--border-subtle)' }}>
              <span>眼卡色</span>
              <input
                type="color"
                value={showcase.cardColorHex}
                onChange={(e) => sendCmd('updateShowcaseConfig', { cardColorHex: e.target.value })}
                className="h-5 w-7 cursor-pointer bg-transparent"
              />
            </label>
          </div>
        </PanelSection>

        <PanelSection
          title="防盗水印与工作室署名"
          uiStyle={uiStyle}
          action={
            <ToggleRow
              label=""
              checked={sc.watermarkEnabled}
              onChange={(v) => sendCmd('updateShowcaseConfig', { watermarkEnabled: v })}
            />
          }
        >
          <input
            type="text"
            disabled={!sc.watermarkEnabled}
            placeholder="输入署名文字"
            value={sc.watermarkText}
            onChange={(e) => sendCmd('updateShowcaseConfig', { watermarkText: e.target.value })}
            className="w-full rounded-lg px-2.5 py-1.5 text-xs outline-none disabled:opacity-45"
            style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
          />
          <div className="flex flex-wrap gap-1">
            {['@璃瞳 LumiIris', '禁止盗图二改', '原创手作 · 盗图必究', '仅作色卡参考'].map((t) => (
              <button
                key={t}
                type="button"
                disabled={!sc.watermarkEnabled}
                onClick={() => sendCmd('setWatermarkTextPreset', { text: t })}
                className="cursor-pointer rounded-full px-2 py-0.5 text-[10.5px] disabled:opacity-45"
                style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
              >
                {t}
              </button>
            ))}
          </div>
          <SegmentedControl<WatermarkPosition>
            layoutId="wm-pos-seg"
            size="xs"
            uiStyle={uiStyle}
            value={sc.watermarkPosition}
            onChange={(v) => sendCmd('updateShowcaseConfig', { watermarkPosition: v })}
            options={[
              { value: 'BOTTOM_RIGHT', label: '右下角' },
              { value: 'BOTTOM_CENTER', label: '底部居中' },
              { value: 'TILED', label: '斜向平铺' },
            ]}
          />
          <NumericSliderRow
            label="平铺密度"
            value={sc.watermarkDensity}
            min={0.4}
            max={2.6}
            step={0.05}
            decimals={2}
            disabled={!sc.watermarkEnabled}
            onChange={(v) => sendCmd('updateShowcaseConfig', { watermarkDensity: v })}
          />
          <NumericSliderRow
            label="水印大小"
            value={sc.watermarkScale}
            min={0.5}
            max={2.5}
            step={0.05}
            decimals={2}
            disabled={!sc.watermarkEnabled}
            onChange={(v) => sendCmd('updateShowcaseConfig', { watermarkScale: v })}
          />
          <NumericSliderRow
            label="透明度"
            value={sc.watermarkOpacity}
            min={0.05}
            max={1}
            step={0.05}
            decimals={2}
            disabled={!sc.watermarkEnabled}
            onChange={(v) => sendCmd('updateShowcaseConfig', { watermarkOpacity: v })}
          />
          <NumericSliderRow
            label="斜度角"
            value={sc.watermarkAngleDeg}
            min={-65}
            max={65}
            step={1}
            decimals={0}
            disabled={sc.watermarkPosition !== 'TILED'}
            onChange={(v) => sendCmd('updateShowcaseConfig', { watermarkAngleDeg: v })}
          />
          <div className="flex gap-2">
            <button
              type="button"
              onClick={() => sendCmd('pickWatermarkImage')}
              className="flex-1 cursor-pointer rounded-lg px-2.5 py-1.5 text-xs font-medium"
              style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
            >
              选择图片 / Logo 水印
            </button>
            {sc.watermarkCustomImagePath && (
              <button
                type="button"
                onClick={() => sendCmd('clearWatermarkImage')}
                className="cursor-pointer rounded-lg px-2.5 py-1.5 text-xs text-red-500"
                style={{ background: 'var(--surface-muted)' }}
              >
                清除
              </button>
            )}
          </div>
        </PanelSection>
      </motion.aside>
    </div>
  )
}
