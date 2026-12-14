import React, { useEffect, useRef, useState } from 'react'
import { AnimatePresence, motion } from 'motion/react'
import { Check, Palette, Plus, RotateCcw, Trash2 } from 'lucide-react'
import { sendCmd } from '../bridge'
import { PRESET_PALETTES } from '../paletteUtils'
import type { CustomThemePalette, DesktopUiThemeStyle } from '../types'

interface PaletteEditorBodyProps {
  uiStyle: DesktopUiThemeStyle
  effectiveDark: boolean
  customPaletteEnabled: boolean
  activeCustomPalette?: CustomThemePalette | null
  savedCustomPalettes: CustomThemePalette[]
  compact?: boolean
  onClose?: () => void
}

function PaletteEditorBody({
  uiStyle,
  effectiveDark,
  customPaletteEnabled,
  activeCustomPalette,
  savedCustomPalettes,
  compact = false,
  onClose,
}: PaletteEditorBodyProps) {
  const [name, setName] = useState(activeCustomPalette?.name || '我的专属色盘')
  const [accentHex, setAccentHex] = useState(activeCustomPalette?.accentHex || '#E15B8C')
  const [useCustomBg, setUseCustomBg] = useState(
    Boolean(activeCustomPalette?.stageLightHex || activeCustomPalette?.stageDarkHex)
  )
  const [stageLightHex, setStageLightHex] = useState(activeCustomPalette?.stageLightHex || '#FFF9FB')
  const [sidebarLightHex, setSidebarLightHex] = useState(activeCustomPalette?.sidebarLightHex || '#FCEEF4')
  const [stageDarkHex, setStageDarkHex] = useState(activeCustomPalette?.stageDarkHex || '#1C1624')
  const [sidebarDarkHex, setSidebarDarkHex] = useState(activeCustomPalette?.sidebarDarkHex || '#130E1A')

  useEffect(() => {
    if (!activeCustomPalette) return
    setAccentHex(activeCustomPalette.accentHex || '#5B5BD6')
    if (activeCustomPalette.name) setName(activeCustomPalette.name)
    if (activeCustomPalette.stageLightHex) setStageLightHex(activeCustomPalette.stageLightHex)
    if (activeCustomPalette.sidebarLightHex) setSidebarLightHex(activeCustomPalette.sidebarLightHex)
    if (activeCustomPalette.stageDarkHex) setStageDarkHex(activeCustomPalette.stageDarkHex)
    if (activeCustomPalette.sidebarDarkHex) setSidebarDarkHex(activeCustomPalette.sidebarDarkHex)
  }, [activeCustomPalette?.id, activeCustomPalette?.accentHex])

  const buildDraftPayload = (overrideAccent?: string, overrideUseBg?: boolean): CustomThemePalette => {
    const bgOn = overrideUseBg ?? useCustomBg
    return {
      id: 'live_custom',
      name: name.trim() || '自定义色盘',
      accentHex: overrideAccent ?? accentHex,
      stageLightHex: bgOn ? stageLightHex : null,
      sidebarLightHex: bgOn ? sidebarLightHex : null,
      stageDarkHex: bgOn ? stageDarkHex : null,
      sidebarDarkHex: bgOn ? sidebarDarkHex : null,
    }
  }

  const triggerLiveApply = (patch?: Partial<CustomThemePalette>, overrideBg?: boolean) => {
    const draft = { ...buildDraftPayload(undefined, overrideBg), ...patch }
    sendCmd('applyCustomPalette', { ...draft })
  }

  return (
    <div className="space-y-3">
      {/* Header Row */}
      <div className="flex items-center justify-between gap-2">
        <div className="min-w-0">
          <div className="font-display flex items-center gap-1.5 text-xs font-semibold" style={{ color: 'var(--text-primary)' }}>
            <Palette className="h-3.5 w-3.5 shrink-0" style={{ color: 'var(--accent)' }} />
            <span>自定义主题色盘</span>
            {customPaletteEnabled && activeCustomPalette && (
              <span
                className="rounded-full px-1.5 py-0.2 text-[10px] font-medium"
                style={{ background: 'var(--accent-soft)', color: 'var(--accent-soft-fg)' }}
              >
                {activeCustomPalette.name}
              </span>
            )}
          </div>
          <div className="text-[10.5px]" style={{ color: 'var(--text-muted)' }}>
            保留当前布局，替换强调色与工作台底色
          </div>
        </div>
        <button
          type="button"
          data-demo="palette-reset"
          onClick={() => sendCmd('resetCustomPalette')}
          className="flex shrink-0 cursor-pointer items-center gap-1 rounded-full px-2.5 py-1 text-[10.5px] font-medium transition-opacity hover:opacity-85"
          style={{
            background: customPaletteEnabled ? 'var(--surface-muted)' : 'var(--accent-soft)',
            border: '1px solid var(--border-subtle)',
            color: customPaletteEnabled ? 'var(--text-secondary)' : 'var(--accent-soft-fg)',
          }}
        >
          <RotateCcw className="h-3 w-3" />
          <span>恢复主题默认</span>
        </button>
      </div>

      {/* Curated Presets */}
      <div>
        <div className="mb-1.5 text-[10.5px] font-medium" style={{ color: 'var(--text-secondary)' }}>
          精选工作室色盘
        </div>
        <div className={`grid gap-1.5 ${compact ? 'grid-cols-3' : 'grid-cols-3 sm:grid-cols-6'}`}>
          {PRESET_PALETTES.map((p) => {
            const active =
              customPaletteEnabled &&
              activeCustomPalette?.id === p.id
            const bgSwatch = effectiveDark ? p.sidebarDarkHex ?? p.stageDarkHex : p.sidebarLightHex ?? p.stageLightHex
            return (
              <button
                key={p.id}
                type="button"
                data-demo={`palette-preset-${p.id}`}
                onClick={() => sendCmd('applyCustomPalette', { ...p })}
                className="flex cursor-pointer items-center gap-1.5 rounded-lg px-2 py-1.5 text-left transition-colors"
                style={{
                  background: active ? 'var(--accent-soft)' : 'var(--surface-muted)',
                  border: active ? `1.5px solid ${p.accentHex}` : '1px solid var(--border-subtle)',
                }}
              >
                <span
                  className="flex h-4 w-4 shrink-0 items-center justify-center rounded-full shadow-xs"
                  style={{
                    background: p.accentHex,
                    boxShadow: bgSwatch ? `0 0 0 2px ${bgSwatch}` : undefined,
                  }}
                >
                  {active && <Check className="h-2.5 w-2.5 text-white" />}
                </span>
                <span className="truncate text-[10.5px] font-medium" style={{ color: 'var(--text-primary)' }}>
                  {p.name}
                </span>
              </button>
            )
          })}
        </div>
      </div>

      {/* Saved Custom Palettes */}
      {savedCustomPalettes.length > 0 && (
        <div>
          <div className="mb-1.5 text-[10.5px] font-medium" style={{ color: 'var(--text-secondary)' }}>
            我保存的色盘
          </div>
          <div className="flex flex-wrap gap-1.5">
            {savedCustomPalettes.map((sp) => {
              const active = customPaletteEnabled && activeCustomPalette?.id === sp.id
              return (
                <div
                  key={sp.id}
                  className="flex items-center gap-1 rounded-full py-0.5 pr-1 pl-2"
                  style={{
                    background: active ? 'var(--accent-soft)' : 'var(--surface-muted)',
                    border: active ? `1px solid ${sp.accentHex}` : '1px solid var(--border-subtle)',
                  }}
                >
                  <button
                    type="button"
                    onClick={() => sendCmd('applyCustomPalette', { ...sp })}
                    className="flex cursor-pointer items-center gap-1.5 text-[10.5px] font-medium"
                    style={{ color: 'var(--text-primary)' }}
                  >
                    <span className="h-3 w-3 rounded-full" style={{ background: sp.accentHex }} />
                    <span>{sp.name}</span>
                  </button>
                  <button
                    type="button"
                    title="删除此色盘"
                    onClick={() => sendCmd('deleteCustomPalette', { id: sp.id })}
                    className="flex h-4 w-4 cursor-pointer items-center justify-center rounded-full opacity-60 hover:bg-red-500/15 hover:text-red-500 hover:opacity-100"
                  >
                    <Trash2 className="h-2.5 w-2.5" />
                  </button>
                </div>
              )
            })}
          </div>
        </div>
      )}

      {/* DIY Color Creator */}
      <div
        className="space-y-2 rounded-xl p-2.5"
        style={{
          background: 'var(--surface-muted)',
          border: '1px solid var(--border-subtle)',
        }}
      >
        <div className="flex items-center justify-between gap-2">
          <span className="text-[10.5px] font-semibold" style={{ color: 'var(--text-primary)' }}>
            自由调色盘 (DIY)
          </span>
          <label className="flex cursor-pointer items-center gap-1.5 text-[10.5px]" style={{ color: 'var(--text-secondary)' }}>
            <input
              type="checkbox"
              checked={useCustomBg}
              onChange={(e) => {
                const next = e.target.checked
                setUseCustomBg(next)
                triggerLiveApply(undefined, next)
              }}
              className="accent-[var(--accent)]"
            />
            <span>自定义背景底调</span>
          </label>
        </div>

        <div className="grid grid-cols-3 gap-2">
          <label
            className="flex cursor-pointer items-center gap-1.5 rounded-lg px-2 py-1"
            style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
          >
            <input
              type="color"
              value={accentHex}
              onChange={(e) => {
                setAccentHex(e.target.value)
                triggerLiveApply({ accentHex: e.target.value })
              }}
              className="h-5 w-5 shrink-0 cursor-pointer border-0 bg-transparent p-0"
            />
            <div className="min-w-0">
              <div className="text-[9.5px]" style={{ color: 'var(--text-muted)' }}>主强调色</div>
              <div className="font-mono-num truncate text-[10px] font-semibold">{accentHex.toUpperCase()}</div>
            </div>
          </label>

          <label
            className={`flex cursor-pointer items-center gap-1.5 rounded-lg px-2 py-1 ${useCustomBg ? '' : 'opacity-45'}`}
            style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
          >
            <input
              type="color"
              value={stageLightHex}
              onChange={(e) => {
                setStageLightHex(e.target.value)
                setSidebarLightHex(e.target.value)
                if (!useCustomBg) setUseCustomBg(true)
                triggerLiveApply({ stageLightHex: e.target.value, sidebarLightHex: e.target.value }, true)
              }}
              className="h-5 w-5 shrink-0 cursor-pointer border-0 bg-transparent p-0"
            />
            <div className="min-w-0">
              <div className="text-[9.5px]" style={{ color: 'var(--text-muted)' }}>浅色底调</div>
              <div className="font-mono-num truncate text-[10px] font-semibold">{stageLightHex.toUpperCase()}</div>
            </div>
          </label>

          <label
            className={`flex cursor-pointer items-center gap-1.5 rounded-lg px-2 py-1 ${useCustomBg ? '' : 'opacity-45'}`}
            style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
          >
            <input
              type="color"
              value={stageDarkHex}
              onChange={(e) => {
                setStageDarkHex(e.target.value)
                setSidebarDarkHex(e.target.value)
                if (!useCustomBg) setUseCustomBg(true)
                triggerLiveApply({ stageDarkHex: e.target.value, sidebarDarkHex: e.target.value }, true)
              }}
              className="h-5 w-5 shrink-0 cursor-pointer border-0 bg-transparent p-0"
            />
            <div className="min-w-0">
              <div className="text-[9.5px]" style={{ color: 'var(--text-muted)' }}>深色底调</div>
              <div className="font-mono-num truncate text-[10px] font-semibold">{stageDarkHex.toUpperCase()}</div>
            </div>
          </label>
        </div>

        <div className="flex items-center gap-1.5 pt-0.5">
          <input
            type="text"
            value={name}
            onChange={(e) => setName(e.target.value)}
            placeholder="色盘名称（如：海盐冰蓝）"
            className="min-w-0 flex-1 rounded-lg px-2.5 py-1 text-[11px] outline-none"
            style={{
              background: 'var(--surface)',
              border: '1px solid var(--border-subtle)',
              color: 'var(--text-primary)',
            }}
          />
          <button
            type="button"
            data-demo="palette-save-custom"
            onClick={() => {
              const payload = buildDraftPayload()
              sendCmd('saveCustomPalette', {
                ...payload,
                id: `custom_${Date.now().toString(36)}`,
              })
              if (onClose) onClose()
            }}
            className="flex shrink-0 cursor-pointer items-center gap-1 rounded-lg px-2.5 py-1 text-[11px] font-semibold transition-opacity hover:opacity-90"
            style={{
              background: 'var(--accent)',
              color: 'var(--accent-fg)',
            }}
          >
            <Plus className="h-3 w-3" />
            <span>保存色盘</span>
          </button>
        </div>
      </div>
    </div>
  )
}

export function ColorPalettePopover({
  uiStyle,
  effectiveDark,
  customPaletteEnabled,
  activeCustomPalette,
  savedCustomPalettes,
  placement = 'bottom-right',
  compactButton = false,
}: {
  uiStyle: DesktopUiThemeStyle
  effectiveDark: boolean
  customPaletteEnabled: boolean
  activeCustomPalette?: CustomThemePalette | null
  savedCustomPalettes: CustomThemePalette[]
  placement?: 'bottom-right' | 'right-end'
  compactButton?: boolean
}) {
  const [open, setOpen] = useState(false)
  const hostRef = useRef<HTMLDivElement>(null)

  useEffect(() => {
    if (!open) return
    const onDown = (e: MouseEvent) => {
      if (hostRef.current && !hostRef.current.contains(e.target as Node)) {
        setOpen(false)
      }
    }
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') setOpen(false)
    }
    window.addEventListener('mousedown', onDown)
    window.addEventListener('keydown', onKey)
    return () => {
      window.removeEventListener('mousedown', onDown)
      window.removeEventListener('keydown', onKey)
    }
  }, [open])

  return (
    <div ref={hostRef} className="relative shrink-0" data-no-drag="true">
      <button
        type="button"
        data-demo="open-palette"
        onClick={() => setOpen((v) => !v)}
        title="自定义主题色盘"
        className={`flex cursor-pointer items-center gap-1.5 transition-colors hover:opacity-90 ${
          compactButton ? 'h-7 px-2 text-[11px]' : 'h-7 px-2.5 text-[11px]'
        }`}
        style={{
          background: customPaletteEnabled ? 'var(--accent-soft)' : 'var(--surface-muted)',
          border: uiStyle === 'CODEX' && !customPaletteEnabled ? 'none' : '1px solid var(--border-subtle)',
          borderRadius: uiStyle === 'CODEX' ? '9999px' : 'var(--radius-control)',
          color: customPaletteEnabled ? 'var(--accent-soft-fg)' : 'var(--text-secondary)',
        }}
      >
        <span
          className="h-3 w-3 shrink-0 rounded-full ring-1 ring-black/15"
          style={{
            background: customPaletteEnabled && activeCustomPalette
              ? activeCustomPalette.accentHex
              : 'conic-gradient(#e15b8c, #d97706, #0d9488, #2563eb, #7c3aed, #e15b8c)',
          }}
        />
        <span className="font-medium whitespace-nowrap">色盘</span>
      </button>

      <AnimatePresence>
        {open && (
          <motion.div
            initial={{ opacity: 0, scale: 0.95, y: placement === 'right-end' ? 4 : -4 }}
            animate={{ opacity: 1, scale: 1, y: 0 }}
            exit={{ opacity: 0, scale: 0.95, y: placement === 'right-end' ? 4 : -4 }}
            transition={{ type: 'spring', stiffness: 460, damping: 34 }}
            className={`dock-frosted fixed-popover absolute z-50 w-[332px] rounded-2xl p-3.5 shadow-2xl ${
              placement === 'right-end'
                ? 'bottom-0 left-full ml-2.5'
                : 'top-full right-0 mt-2'
            }`}
            style={{
              background: 'var(--stage-bg)',
              border: '1px solid var(--border-strong)',
            }}
          >
            <PaletteEditorBody
              uiStyle={uiStyle}
              effectiveDark={effectiveDark}
              customPaletteEnabled={customPaletteEnabled}
              activeCustomPalette={activeCustomPalette}
              savedCustomPalettes={savedCustomPalettes}
              compact
              onClose={() => setOpen(false)}
            />
          </motion.div>
        )}
      </AnimatePresence>
    </div>
  )
}

export function ColorPaletteStudioSection({
  uiStyle,
  effectiveDark,
  customPaletteEnabled,
  activeCustomPalette,
  savedCustomPalettes,
}: {
  uiStyle: DesktopUiThemeStyle
  effectiveDark: boolean
  customPaletteEnabled: boolean
  activeCustomPalette?: CustomThemePalette | null
  savedCustomPalettes: CustomThemePalette[]
}) {
  return (
    <div
      className="p-3.5"
      style={{
        background: uiStyle === 'CODEX' ? 'transparent' : 'var(--surface)',
        border: uiStyle === 'CODEX' ? 'none' : '1px solid var(--border-subtle)',
        borderBottom: uiStyle === 'CODEX' ? '1px solid var(--border-subtle)' : undefined,
        borderRadius: uiStyle === 'CODEX' ? '0px' : 'var(--radius-card)',
      }}
    >
      <PaletteEditorBody
        uiStyle={uiStyle}
        effectiveDark={effectiveDark}
        customPaletteEnabled={customPaletteEnabled}
        activeCustomPalette={activeCustomPalette}
        savedCustomPalettes={savedCustomPalettes}
      />
    </div>
  )
}
