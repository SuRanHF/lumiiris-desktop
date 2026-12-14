import React, { useEffect, useState } from 'react'
import { AnimatePresence, motion } from 'motion/react'
import { X } from 'lucide-react'
import type { DesktopUiThemeStyle } from '../types'

interface SegOption<T extends string> {
  value: T
  label: string
}

export function SegmentedControl<T extends string>({
  options,
  value,
  onChange,
  layoutId,
  uiStyle = 'REUI',
  size = 'sm',
}: {
  options: SegOption<T>[]
  value: T
  onChange: (val: T) => void
  layoutId: string
  uiStyle?: DesktopUiThemeStyle
  size?: 'xs' | 'sm'
}) {
  const isClaude = uiStyle === 'CLAUDE_CODE'
  const isAntigravity = uiStyle === 'ANTIGRAVITY'
  const isCodex = uiStyle === 'CODEX'

  const spring = isAntigravity
    ? { type: 'spring' as const, stiffness: 360, damping: 28 }
    : isCodex
    ? { duration: 0.16, ease: 'easeOut' as const }
    : { type: 'spring' as const, stiffness: 520, damping: 36 }

  if (isClaude) {
    return (
      <div
        className="relative flex w-full items-center gap-1"
        style={{ borderBottom: '1px solid var(--border-strong)' }}
      >
        {options.map((opt) => {
          const active = opt.value === value
          return (
            <button
              key={opt.value}
              type="button"
              onClick={() => onChange(opt.value)}
              className={`relative flex-1 cursor-pointer select-none truncate rounded-t-md font-medium transition-colors ${
                size === 'xs' ? 'px-2 py-1 text-[11px]' : 'px-2.5 py-1.5 text-[11.5px]'
              }`}
              style={{
                background: active ? 'var(--accent-soft)' : 'transparent',
                color: active ? 'var(--accent-soft-fg)' : 'var(--text-secondary)',
              }}
            >
              <span className="relative z-10">{opt.label}</span>
              {active && (
                <motion.span
                  layoutId={layoutId}
                  transition={spring}
                  className="absolute right-1 -bottom-[1px] left-1 h-[2px] rounded-full"
                  style={{ background: 'var(--accent)' }}
                />
              )}
            </button>
          )
        })}
      </div>
    )
  }

  return (
    <div
      className="relative flex w-full items-center gap-0.5 p-0.5"
      style={{
        background: 'var(--surface-muted)',
        border: isCodex ? 'none' : '1px solid var(--border-subtle)',
        borderRadius: isCodex ? '9999px' : 'var(--radius-control)',
      }}
    >
      {options.map((opt) => {
        const active = opt.value === value
        const pillRadius = isCodex ? '9999px' : 'calc(var(--radius-control) - 2px)'
        return (
          <button
            key={opt.value}
            type="button"
            onClick={() => onChange(opt.value)}
            className={`relative flex-1 cursor-pointer select-none truncate font-medium transition-colors ${
              size === 'xs' ? 'px-2 py-1 text-[11px]' : 'px-2.5 py-1.5 text-[11.5px]'
            }`}
            style={{
              color: active ? 'var(--surface-active-fg)' : 'var(--text-secondary)',
              borderRadius: pillRadius,
            }}
          >
            {active && (
              <motion.span
                layoutId={layoutId}
                transition={spring}
                className="absolute inset-0 shadow-xs"
                style={{
                  background: 'var(--surface-active)',
                  borderRadius: pillRadius,
                }}
              />
            )}
            <span className="relative z-10">{opt.label}</span>
          </button>
        )
      })}
    </div>
  )
}

export function NumericSliderRow({
  label,
  value,
  min,
  max,
  step = 0.5,
  decimals = 1,
  unit = '',
  disabled = false,
  onChange,
}: {
  label: string
  value: number
  min: number
  max: number
  step?: number
  decimals?: number
  unit?: string
  disabled?: boolean
  onChange: (val: number) => void
}) {
  const [draft, setDraft] = useState(value.toFixed(decimals))
  const [editing, setEditing] = useState(false)

  useEffect(() => {
    if (!editing) {
      setDraft(value.toFixed(decimals))
    }
  }, [value, decimals, editing])

  const commit = () => {
    setEditing(false)
    const num = Number.parseFloat(draft)
    if (!Number.isFinite(num)) {
      setDraft(value.toFixed(decimals))
      return
    }
    const clamped = Math.min(max, Math.max(min, num))
    setDraft(clamped.toFixed(decimals))
    if (Math.abs(clamped - value) > 1e-4) onChange(clamped)
  }

  return (
    <div className={`grid grid-cols-[58px_1fr_66px] items-center gap-1.5 ${disabled ? 'opacity-45 pointer-events-none' : ''}`}>
      <span className="truncate text-[11.5px]" style={{ color: 'var(--text-secondary)' }}>
        {label}
      </span>
      <input
        type="range"
        className="lumi-range w-full"
        min={min}
        max={max}
        step={step}
        value={Math.min(max, Math.max(min, value))}
        disabled={disabled}
        onChange={(e) => onChange(Number.parseFloat(e.target.value))}
      />
      <div
        className="flex items-center overflow-hidden px-1.5 py-0.5"
        style={{
          background: 'var(--surface)',
          border: '1px solid var(--border-subtle)',
          borderRadius: 'var(--radius-control)',
        }}
      >
        <input
          type="text"
          value={draft}
          disabled={disabled}
          onFocus={() => setEditing(true)}
          onChange={(e) => setDraft(e.target.value)}
          onBlur={commit}
          onKeyDown={(e) => {
            if (e.key === 'Enter') commit()
            if (e.key === 'Escape') {
              setEditing(false)
              setDraft(value.toFixed(decimals))
            }
          }}
          className="font-mono-num w-full bg-transparent text-right text-[11px] outline-none"
          style={{ color: 'var(--text-primary)' }}
        />
        {unit && (
          <span className="ml-0.5 text-[10px]" style={{ color: 'var(--text-muted)' }}>
            {unit}
          </span>
        )}
      </div>
    </div>
  )
}

export function ToggleRow({
  label,
  hint,
  checked,
  disabled = false,
  onChange,
}: {
  label: string
  hint?: string
  checked: boolean
  disabled?: boolean
  onChange: (val: boolean) => void
}) {
  return (
    <div className={`flex items-center justify-between gap-2 py-0.5 ${disabled ? 'opacity-45 pointer-events-none' : ''}`}>
      <div className="min-w-0">
        <div className="truncate text-[12px]" style={{ color: 'var(--text-primary)' }}>
          {label}
        </div>
        {hint && (
          <div className="text-[10.5px]" style={{ color: 'var(--text-muted)' }}>
            {hint}
          </div>
        )}
      </div>
      <button
        type="button"
        role="switch"
        aria-checked={checked}
        onClick={() => onChange(!checked)}
        className="relative inline-flex h-5 w-9 shrink-0 cursor-pointer items-center rounded-full p-0.5 transition-colors"
        style={{
          background: checked ? 'var(--accent)' : 'var(--border-strong)',
        }}
      >
        <motion.span
          layout
          transition={{ type: 'spring', stiffness: 550, damping: 34 }}
          className="block h-4 w-4 rounded-full shadow-xs"
          style={{
            background: checked ? 'var(--accent-fg)' : '#ffffff',
            marginLeft: checked ? 'auto' : '0px',
          }}
        />
      </button>
    </div>
  )
}

export function PanelSection({
  title,
  subtitle,
  action,
  uiStyle,
  children,
}: {
  title?: string
  subtitle?: string
  action?: React.ReactNode
  uiStyle: DesktopUiThemeStyle
  children: React.ReactNode
}) {
  const isCodex = uiStyle === 'CODEX'
  const isReui = uiStyle === 'REUI'

  return (
    <div
      className={`${isCodex ? 'px-1 py-3' : 'p-3'} transition-colors`}
      style={{
        background: isCodex ? 'transparent' : 'var(--surface)',
        border: isCodex ? 'none' : '1px solid var(--border-subtle)',
        borderBottom: isCodex ? '1px solid var(--border-subtle)' : undefined,
        borderRadius: isCodex ? '0px' : 'var(--radius-card)',
        boxShadow: isReui ? '0 1px 2px rgba(0,0,0,0.03)' : undefined,
      }}
    >
      {(title || action) && (
        <div
          className={`flex items-center justify-between gap-2 ${
            isReui ? '-mx-3 mb-2.5 px-3 pb-2' : 'mb-2.5'
          }`}
          style={{
            borderBottom: isReui ? '1px solid var(--border-subtle)' : undefined,
          }}
        >
          <div className="min-w-0">
            {title && (
              <div className="font-display truncate text-[12.5px] font-semibold" style={{ color: 'var(--text-primary)' }}>
                {title}
              </div>
            )}
            {subtitle && (
              <div className="truncate text-[10.5px]" style={{ color: 'var(--text-muted)' }}>
                {subtitle}
              </div>
            )}
          </div>
          {action}
        </div>
      )}
      <div className="space-y-2.5">{children}</div>
    </div>
  )
}

export function ModalShell({
  open,
  title,
  subtitle,
  widthClass = 'max-w-3xl',
  onClose,
  footer,
  children,
}: {
  open: boolean
  title: string
  subtitle?: string
  widthClass?: string
  onClose: () => void
  footer?: React.ReactNode
  children: React.ReactNode
}) {
  useEffect(() => {
    if (!open) return
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose()
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [open, onClose])

  return (
    <AnimatePresence>
      {open && (
        <motion.div
          initial={{ opacity: 0 }}
          animate={{ opacity: 1 }}
          exit={{ opacity: 0 }}
          transition={{ duration: 0.16 }}
          className="fixed inset-0 z-50 flex items-center justify-center bg-black/45 p-5 backdrop-blur-sm"
          onMouseDown={(e) => {
            if (e.target === e.currentTarget) onClose()
          }}
        >
          <motion.div
            initial={{ opacity: 0, scale: 0.98, y: 6 }}
            animate={{ opacity: 1, scale: 1, y: 0 }}
            exit={{ opacity: 0, scale: 0.98, y: 6 }}
            transition={{ duration: 0.14, ease: 'easeOut' }}
            className={`flex max-h-[88vh] w-full flex-col overflow-hidden shadow-2xl ${widthClass}`}
            style={{
              background: 'var(--surface)',
              border: '1px solid var(--border-strong)',
              borderRadius: '14px',
            }}
          >
            <div
              className="flex items-center justify-between gap-3 px-5 py-3.5"
              style={{ borderBottom: '1px solid var(--border-subtle)' }}
            >
              <div className="min-w-0">
                <h2 className="font-display truncate text-[15px] font-semibold" style={{ color: 'var(--text-primary)' }}>
                  {title}
                </h2>
                {subtitle && (
                  <p className="mt-0.5 truncate text-[11.5px]" style={{ color: 'var(--text-muted)' }}>
                    {subtitle}
                  </p>
                )}
              </div>
              <button
                type="button"
                onClick={onClose}
                className="flex h-7 w-7 shrink-0 cursor-pointer items-center justify-center rounded-lg transition-colors hover:bg-black/10"
                style={{ color: 'var(--text-secondary)' }}
              >
                <X className="h-4 w-4" />
              </button>
            </div>
            <div className="min-h-0 flex-1 overflow-y-auto px-5 py-4">{children}</div>
            {footer && (
              <div
                className="flex items-center justify-end gap-2 px-5 py-3"
                style={{
                  borderTop: '1px solid var(--border-subtle)',
                  background: 'var(--surface-muted)',
                }}
              >
                {footer}
              </div>
            )}
          </motion.div>
        </motion.div>
      )}
    </AnimatePresence>
  )
}

export function TextPromptModal({
  open,
  title,
  label,
  initialValue,
  confirmLabel = '确认',
  onCancel,
  onConfirm,
}: {
  open: boolean
  title: string
  label: string
  initialValue: string
  confirmLabel?: string
  onCancel: () => void
  onConfirm: (val: string) => void
}) {
  const [val, setVal] = useState(initialValue)

  useEffect(() => {
    if (open) setVal(initialValue)
  }, [open, initialValue])

  return (
    <ModalShell
      open={open}
      title={title}
      widthClass="max-w-md"
      onClose={onCancel}
      footer={
        <>
          <button
            type="button"
            onClick={onCancel}
            className="cursor-pointer rounded-lg px-3.5 py-1.5 text-xs font-medium"
            style={{
              background: 'var(--surface)',
              border: '1px solid var(--border-subtle)',
              color: 'var(--text-secondary)',
            }}
          >
            取消
          </button>
          <button
            type="button"
            onClick={() => {
              if (val.trim()) onConfirm(val.trim())
            }}
            className="cursor-pointer rounded-lg px-4 py-1.5 text-xs font-semibold"
            style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
          >
            {confirmLabel}
          </button>
        </>
      }
    >
      <div className="space-y-2">
        <label className="block text-xs font-medium" style={{ color: 'var(--text-secondary)' }}>
          {label}
        </label>
        <input
          autoFocus
          type="text"
          value={val}
          onChange={(e) => setVal(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === 'Enter' && val.trim()) onConfirm(val.trim())
          }}
          className="w-full rounded-lg px-3 py-2 text-xs outline-none"
          style={{
            background: 'var(--surface)',
            border: '1px solid var(--border-strong)',
            color: 'var(--text-primary)',
          }}
        />
      </div>
    </ModalShell>
  )
}

export function PanelResizeHandle({
  orientation,
  reverse = false,
  onResizeDelta,
  onReset,
  title = '拖动调整区域大小（双击恢复默认）',
}: {
  orientation: 'vertical' | 'horizontal'
  reverse?: boolean
  onResizeDelta: (deltaPx: number) => void
  onReset: () => void
  title?: string
}) {
  const isVertical = orientation === 'vertical'
  const lastPosRef = React.useRef<number | null>(null)

  return (
    <div
      role="separator"
      aria-orientation={orientation}
      title={title}
      data-no-drag="true"
      onDoubleClick={(e) => {
        e.stopPropagation()
        onReset()
      }}
      onPointerDown={(e) => {
        e.preventDefault()
        e.stopPropagation()
        ;(e.currentTarget as HTMLElement).setPointerCapture(e.pointerId)
        lastPosRef.current = isVertical ? e.clientX : e.clientY
      }}
      onPointerMove={(e) => {
        if (lastPosRef.current === null) return
        const pos = isVertical ? e.clientX : e.clientY
        const rawDelta = pos - lastPosRef.current
        if (Math.abs(rawDelta) >= 1) {
          lastPosRef.current = pos
          onResizeDelta(reverse ? -rawDelta : rawDelta)
        }
      }}
      onPointerUp={(e) => {
        if (lastPosRef.current !== null) {
          lastPosRef.current = null
          try {
            ;(e.currentTarget as HTMLElement).releasePointerCapture(e.pointerId)
          } catch {
            // ignore
          }
        }
      }}
      onPointerCancel={() => {
        lastPosRef.current = null
      }}
      className={
        isVertical
          ? 'group relative z-30 flex h-full w-[5px] shrink-0 cursor-col-resize items-center justify-center select-none'
          : 'group relative z-30 flex h-[5px] w-full shrink-0 cursor-row-resize items-center justify-center select-none'
      }
      style={{ touchAction: 'none' }}
    >
      <div
        className={
          isVertical
            ? 'h-9 w-[2.5px] rounded-full opacity-0 transition-opacity duration-150 group-hover:opacity-100'
            : 'h-[2.5px] w-10 rounded-full opacity-0 transition-opacity duration-150 group-hover:opacity-100'
        }
        style={{ background: 'var(--accent)' }}
      />
    </div>
  )
}
