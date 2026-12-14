import React, { useState } from 'react'
import { AnimatePresence, motion } from 'motion/react'
import {
  BookmarkPlus,
  Check,
  ChevronDown,
  ChevronRight,
  Eye,
  EyeOff,
  FileText,
  FolderOpen,
  FolderPlus,
  Image as ImageIcon,
  Layers,
  Library,
  Link2,
  Pencil,
  Plus,
  Printer,
  RotateCcw,
  Ruler,
  Sliders,
  Sparkles,
  Trash2,
  Unlink,
  X,
  Zap,
} from 'lucide-react'
import { sendCmd } from '../bridge'
import { usePanelDimensions } from '../panelLayout'
import { SHELL_MORPH_SPRING } from '../components/TitleBar'
import { InteractiveSheetCanvas } from '../components/InteractiveSheetCanvas'
import { QuickBatchExportModal } from '../components/QuickBatchExportModal'
import {
  NumericSliderRow,
  PanelResizeHandle,
  PanelSection,
  SegmentedControl,
  TextPromptModal,
  ToggleRow,
} from '../components/UiPrimitives'
import type {
  ArrangementMode,
  CutLineStyle,
  DesktopUiThemeStyle,
  FillStrategy,
  GroupSplitDirection,
  LayoutUnitMode,
  MarginAlignmentMode,
  MultiColorOrderMode,
  OutputColorMode,
  StudioCatalog,
  WorkspaceStateDto,
  ZoneLabelPlacement,
} from '../types'

let persistedCollapsedGroups: Record<string, boolean> = {}
let persistedShowGlobalBatch = false

const EYE_BASE_SWATCHES = [
  { hex: '#ffffff', label: '纯白' },
  { hex: '#faf6f0', label: '奶白' },
  { hex: '#fff1f2', label: '浅樱' },
  { hex: '#e2e8f0', label: '雾灰' },
  { hex: '#18181b', label: '暗黑' },
]

function argbToHex6(argb: number): string {
  const r = ((argb >>> 16) & 0xff).toString(16).padStart(2, '0')
  const g = ((argb >>> 8) & 0xff).toString(16).padStart(2, '0')
  const b = (argb & 0xff).toString(16).padStart(2, '0')
  return `#${r}${g}${b}`
}

export function AssetLibraryContent({
  workspace,
  uiStyle,
  onOpenEyeLibrary,
}: {
  workspace: WorkspaceStateDto
  uiStyle: DesktopUiThemeStyle
  onOpenEyeLibrary?: () => void
}) {
  const isCodex = uiStyle === 'CODEX'
  const isClaude = uiStyle === 'CLAUDE_CODE'
  const [collapsedGroups, setCollapsedGroups] = useState<Record<string, boolean>>(() => persistedCollapsedGroups)
  const [showGlobalBatch, setShowGlobalBatch] = useState<boolean>(() => persistedShowGlobalBatch)
  const [editingGroupId, setEditingGroupId] = useState<string | null>(null)
  const [editingGroupName, setEditingGroupName] = useState('')
  const [bindMode, setBindMode] = useState(false)
  const [bindSelectedIds, setBindSelectedIds] = useState<string[]>([])
  const groups = workspace.assetGroups ?? []
  const libraryCount = workspace.libraryEntries?.length ?? 0

  const toggleBindSelect = (assetId: string) => {
    setBindSelectedIds((prev) =>
      prev.includes(assetId) ? prev.filter((id) => id !== assetId) : [...prev, assetId],
    )
  }

  const commitManualBind = () => {
    if (bindSelectedIds.length < 2) return
    sendCmd('bindColorFamily', { assetIds: bindSelectedIds })
    setBindSelectedIds([])
  }

  const startEditGroup = (groupId: string, currentName: string) => {
    setEditingGroupId(groupId)
    setEditingGroupName(currentName)
  }

  const commitEditGroup = () => {
    if (!editingGroupId) return
    const trimmed = editingGroupName.trim()
    if (trimmed) {
      sendCmd('renameAssetGroup', { groupId: editingGroupId, name: trimmed })
    }
    setEditingGroupId(null)
  }

  const toggleGroupCollapsed = (groupId: string) => {
    setCollapsedGroups((prev) => {
      const next = { ...prev, [groupId]: !prev[groupId] }
      persistedCollapsedGroups = next
      return next
    })
  }

  const toggleShowGlobalBatch = () => {
    setShowGlobalBatch((v) => {
      const next = !v
      persistedShowGlobalBatch = next
      return next
    })
  }

  return (
    <div className="flex min-h-0 flex-1 flex-col overflow-hidden">
      {/* Header */}
      <div className="mb-1.5 flex items-center justify-between gap-1">
        <div className="flex min-w-0 items-center gap-1.5">
          <span className="font-display truncate text-[13px] font-semibold">眼珠素材库</span>
          <span
            className="font-mono-num shrink-0 rounded-full px-1.5 py-0.5 text-[10px] font-semibold"
            style={{ background: 'var(--surface-muted)', color: 'var(--text-secondary)' }}
          >
            {workspace.assets.length}
          </span>
        </div>
        <div className="flex shrink-0 items-center gap-1">
          {onOpenEyeLibrary && (
            <button
              type="button"
              onClick={onOpenEyeLibrary}
              title="打开眼珠库（已保存的眼珠可随时再次导入）"
              className="flex h-6 cursor-pointer items-center gap-1 rounded-lg px-2 text-[10.5px] font-semibold transition-opacity hover:opacity-85"
              style={{
                background: 'var(--accent-soft)',
                color: 'var(--accent-soft-fg)',
                border: '1px solid var(--border-subtle)',
              }}
            >
              <Library className="h-3 w-3 shrink-0" />
              <span>眼珠库</span>
              {libraryCount > 0 && (
                <span className="font-mono-num text-[9.5px] opacity-85">({libraryCount})</span>
              )}
            </button>
          )}
          <button
            type="button"
            disabled={!workspace.hasAssets}
            onClick={() => sendCmd('clearAllAssets')}
            title="清空全部素材"
            className="flex h-6 w-6 shrink-0 cursor-pointer items-center justify-center rounded-lg transition-colors hover:bg-red-500/10 hover:text-red-500 disabled:opacity-35"
            style={{ color: 'var(--text-muted)' }}
          >
            <Trash2 className="h-3.5 w-3.5" />
          </button>
        </div>
      </div>

      {/* Primary Import Actions */}
      <div className="mb-1.5 grid grid-cols-2 gap-1.5">
        <button
          type="button"
          onClick={() => sendCmd('openImportPicker')}
          className="flex cursor-pointer items-center justify-center gap-1 whitespace-nowrap px-2 py-1 text-[11px] font-medium transition-opacity hover:opacity-85"
          style={{
            background: 'var(--accent)',
            color: 'var(--accent-fg)',
            borderRadius: isCodex ? '9999px' : 'var(--radius-control)',
          }}
        >
          <Plus className="h-3.5 w-3.5 shrink-0" />
          <span>添加素材</span>
        </button>
        <button
          type="button"
          onClick={() => sendCmd('openOriginalSizeImportPicker')}
          title="按 PNG/PSD 原图内嵌 DPI 物理尺寸 1:1 导入每个眼珠，保持原图清晰度不变"
          className="flex cursor-pointer items-center justify-center gap-1 whitespace-nowrap px-2 py-1 text-[11px] font-medium transition-opacity hover:opacity-85"
          style={{
            background: 'var(--accent-soft)',
            color: 'var(--accent-soft-fg)',
            border: '1px solid var(--border-subtle)',
            borderRadius: isCodex ? '9999px' : 'var(--radius-control)',
          }}
        >
          <Ruler className="h-3 w-3 shrink-0" />
          <span>1:1 原尺寸</span>
        </button>
      </div>

      {/* Default 1:1 Original Size Import Switch */}
      <div
        className="mb-2 flex items-center justify-between gap-2 px-2.5 py-1.5"
        style={{
          background: isCodex ? 'var(--surface-muted)' : 'var(--surface)',
          border: isCodex ? 'none' : '1px solid var(--border-subtle)',
          borderRadius: 'var(--radius-control)',
        }}
        title="开启后，直接点击添加或拖入 PNG/PSD 时默认按原图物理尺寸 1:1 导入并保留原像素清晰度"
      >
        <span className="truncate text-[10.5px] font-medium" style={{ color: 'var(--text-secondary)' }}>
          拖入/添加默认按原尺寸 1:1
        </span>
        <button
          type="button"
          onClick={() => sendCmd('setImportOriginalSize', { value: !workspace.importOriginalSize })}
          className="relative h-4 w-7 shrink-0 cursor-pointer rounded-full transition-colors"
          style={{
            background: workspace.importOriginalSize ? 'var(--accent)' : 'var(--border-strong)',
          }}
        >
          <span
            className="block h-3 w-3 rounded-full bg-white shadow transition-transform"
            style={{
              transform: workspace.importOriginalSize ? 'translateX(14px)' : 'translateX(2px)',
            }}
          />
        </button>
      </div>

      {/* Color-Family Subgroup Binding Bar (auto-detect + manual bind/unbind) */}
      {workspace.assets.length >= 2 && (
        <div
          className="mb-2 px-2 py-1.5"
          style={{
            background: bindMode
              ? 'var(--accent-soft)'
              : isCodex
              ? 'var(--surface-muted)'
              : 'var(--surface)',
            border: bindMode
              ? '1px solid var(--accent)'
              : isCodex
              ? 'none'
              : '1px solid var(--border-subtle)',
            borderRadius: 'var(--radius-control)',
          }}
        >
          {bindMode ? (
            <div className="flex items-center justify-between gap-1">
              <span
                className="truncate text-[10.5px] font-semibold"
                style={{ color: 'var(--accent-soft-fg)' }}
              >
                点选同色款式 ({bindSelectedIds.length})
              </span>
              <div className="flex shrink-0 items-center gap-1">
                <button
                  type="button"
                  disabled={bindSelectedIds.length < 2}
                  onClick={commitManualBind}
                  className="cursor-pointer rounded px-2 py-0.5 text-[10px] font-semibold disabled:opacity-40"
                  style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
                >
                  绑定小组
                </button>
                <button
                  type="button"
                  onClick={() => {
                    setBindMode(false)
                    setBindSelectedIds([])
                  }}
                  className="cursor-pointer rounded px-1.5 py-0.5 text-[10px] font-medium"
                  style={{
                    background: 'var(--surface)',
                    color: 'var(--text-secondary)',
                    border: '1px solid var(--border-subtle)',
                  }}
                >
                  完成
                </button>
              </div>
            </div>
          ) : (
            <div className="flex items-center justify-between gap-1">
              <span
                className="shrink-0 text-[10px] font-medium"
                style={{ color: 'var(--text-secondary)' }}
                title="同色异款（如有爱心/没爱心）绑成同色小组后，在「同色分块避让」下将紧挨排在一起"
              >
                同色小组
              </span>
              <div className="flex shrink-0 items-center gap-1">
                <button
                  type="button"
                  onClick={() => sendCmd('autoDetectColorFamilies')}
                  title="自动按外圈虹膜颜色匹配同色异款（支持跨导入组匹配）"
                  className="flex h-5.5 cursor-pointer items-center gap-1 rounded px-1.5 text-[10px] font-medium transition-opacity hover:opacity-85"
                  style={{
                    background: 'var(--surface-muted)',
                    color: 'var(--text-primary)',
                    border: '1px solid var(--border-subtle)',
                  }}
                >
                  <Sparkles className="h-2.5 w-2.5 shrink-0" />
                  <span>识别同色</span>
                </button>
                <button
                  type="button"
                  onClick={() => {
                    setBindMode(true)
                    setBindSelectedIds([])
                  }}
                  title="手动勾选 2 款及以上眼珠绑定为同色小组"
                  className="flex h-5.5 cursor-pointer items-center gap-1 rounded px-1.5 text-[10px] font-medium transition-opacity hover:opacity-85"
                  style={{
                    background: 'var(--accent-soft)',
                    color: 'var(--accent-soft-fg)',
                  }}
                >
                  <Link2 className="h-2.5 w-2.5 shrink-0" />
                  <span>手动绑定</span>
                </button>
                {workspace.hasColorFamilies && (
                  <button
                    type="button"
                    onClick={() => sendCmd('clearAllColorFamilies')}
                    title="清空全部同色小组绑定"
                    className="flex h-5.5 w-5.5 cursor-pointer items-center justify-center rounded opacity-75 hover:bg-red-500/10 hover:text-red-500 hover:opacity-100"
                    style={{ color: 'var(--text-muted)' }}
                  >
                    <Unlink className="h-3 w-3" />
                  </button>
                )}
              </div>
            </div>
          )}
        </div>
      )}

      {/* Optional Cross-Group Global Quick Bar when >= 2 import groups */}
      {workspace.hasAssets && groups.length >= 2 && (
        <div
          className="mb-2 p-2"
          style={{
            background: isCodex ? 'var(--surface-muted)' : 'var(--surface)',
            border: isCodex ? 'none' : '1px solid var(--border-subtle)',
            borderRadius: 'var(--radius-control)',
          }}
        >
          <button
            type="button"
            onClick={toggleShowGlobalBatch}
            className="flex w-full cursor-pointer items-center justify-between gap-1 text-left"
          >
            <span className="truncate text-[10.5px] font-semibold" style={{ color: 'var(--text-secondary)' }}>
              跨组统调全部 ({groups.length} 组 · {workspace.assets.length} 款)
            </span>
            {showGlobalBatch ? (
              <ChevronDown className="h-3.5 w-3.5 shrink-0" style={{ color: 'var(--text-muted)' }} />
            ) : (
              <ChevronRight className="h-3.5 w-3.5 shrink-0" style={{ color: 'var(--text-muted)' }} />
            )}
          </button>
          {showGlobalBatch && (
            <div className="mt-2 space-y-1.5">
              <div className="flex items-center gap-1">
                <button
                  type="button"
                  onClick={() => sendCmd('decrementAllAssetsCount')}
                  className="flex h-6 w-6 shrink-0 cursor-pointer items-center justify-center rounded-md text-xs font-bold hover:opacity-80"
                  style={{
                    background: isCodex ? 'var(--stage-bg)' : 'var(--surface-muted)',
                    border: isCodex ? 'none' : '1px solid var(--border-subtle)',
                  }}
                >
                  −
                </button>
                <input
                  type="number"
                  min={1}
                  max={500}
                  value={workspace.batchAllAssetsCount}
                  onChange={(e) => {
                    const n = Number.parseInt(e.target.value, 10)
                    if (Number.isFinite(n)) sendCmd('setBatchAllAssetsCount', { count: n })
                  }}
                  className="font-mono-num h-6 min-w-0 flex-1 rounded-md px-1.5 text-center text-[11.5px] font-semibold outline-none"
                  style={{
                    background: 'var(--stage-bg)',
                    border: '1px solid var(--border-subtle)',
                    color: 'var(--text-primary)',
                  }}
                />
                <button
                  type="button"
                  onClick={() => sendCmd('incrementAllAssetsCount')}
                  className="flex h-6 w-6 shrink-0 cursor-pointer items-center justify-center rounded-md text-xs font-bold hover:opacity-80"
                  style={{
                    background: isCodex ? 'var(--stage-bg)' : 'var(--surface-muted)',
                    border: isCodex ? 'none' : '1px solid var(--border-subtle)',
                  }}
                >
                  +
                </button>
                <button
                  type="button"
                  onClick={() => sendCmd('applyBatchAllAssetsCount', { count: workspace.batchAllAssetsCount })}
                  className="shrink-0 cursor-pointer whitespace-nowrap rounded-md px-2 py-1 text-[10.5px] font-medium"
                  style={{
                    background: 'var(--surface-active)',
                    color: 'var(--surface-active-fg)',
                  }}
                >
                  设全部
                </button>
              </div>
              <div className="flex flex-wrap gap-1">
                {[1, 2, 4, 6, 10].map((preset) => (
                  <button
                    key={preset}
                    type="button"
                    onClick={() => sendCmd('setAllAssetsCountPreset', { count: preset })}
                    className="font-mono-num flex-1 cursor-pointer rounded-full py-0.5 text-[10px] font-medium transition-colors hover:opacity-85"
                    style={{
                      background: isCodex ? 'var(--stage-bg)' : 'var(--surface-muted)',
                      border: isCodex ? 'none' : '1px solid var(--border-subtle)',
                      color: 'var(--text-secondary)',
                    }}
                  >
                    全{preset}
                  </button>
                ))}
              </div>
            </div>
          )}
        </div>
      )}

      {/* Import Groups & Asset Cards */}
      <div className="min-h-0 flex-1 space-y-2.5 overflow-y-auto pr-0.5">
        {groups.map((grp, gIdx) => {
          const isCollapsed = !!collapsedGroups[grp.id]
          const groupEnabled = grp.enabled ?? grp.assets.some((a) => a.enabled !== false)
          const enabledCount = grp.enabledCount ?? grp.assets.filter((a) => a.enabled !== false).length
          return (
            <div
              key={grp.id}
              className="p-2 transition-opacity"
              style={{
                background: isCodex ? 'var(--surface-muted)' : 'var(--surface)',
                border: isCodex ? 'none' : '1px solid var(--border-subtle)',
                borderRadius: 'var(--radius-card)',
                opacity: groupEnabled ? 1 : 0.68,
              }}
            >
              {/* Group Header */}
              {editingGroupId === grp.id ? (
                <div className="flex items-center gap-1" onClick={(e) => e.stopPropagation()}>
                  <span
                    className="font-mono-num shrink-0 rounded px-1 py-0.2 text-[9.5px] font-bold"
                    style={{ background: 'var(--accent-soft)', color: 'var(--accent-soft-fg)' }}
                  >
                    组{gIdx + 1}
                  </span>
                  <input
                    type="text"
                    autoFocus
                    maxLength={24}
                    value={editingGroupName}
                    onChange={(e) => setEditingGroupName(e.target.value)}
                    onFocus={(e) => e.currentTarget.select()}
                    onKeyDown={(e) => {
                      if (e.key === 'Enter') {
                        e.preventDefault()
                        commitEditGroup()
                      } else if (e.key === 'Escape') {
                        e.preventDefault()
                        setEditingGroupId(null)
                      }
                    }}
                    className="h-6 min-w-0 flex-1 rounded px-1.5 text-[11px] font-semibold outline-none"
                    style={{
                      background: 'var(--stage-bg)',
                      border: '1px solid var(--accent)',
                      color: 'var(--text-primary)',
                    }}
                  />
                  <button
                    type="button"
                    title="保存分组名称"
                    onClick={commitEditGroup}
                    className="flex h-5.5 w-5.5 shrink-0 cursor-pointer items-center justify-center rounded hover:opacity-85"
                    style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
                  >
                    <Check className="h-3 w-3" />
                  </button>
                  <button
                    type="button"
                    title="取消改名"
                    onClick={() => setEditingGroupId(null)}
                    className="flex h-5.5 w-5.5 shrink-0 cursor-pointer items-center justify-center rounded hover:bg-black/10"
                    style={{ color: 'var(--text-muted)' }}
                  >
                    <X className="h-3 w-3" />
                  </button>
                </div>
              ) : (
                <div className="flex items-center justify-between gap-0.5">
                  <button
                    type="button"
                    onClick={() => toggleGroupCollapsed(grp.id)}
                    className="flex min-w-0 flex-1 cursor-pointer items-center gap-1 text-left"
                  >
                    {isCollapsed ? (
                      <ChevronRight className="h-3.5 w-3.5 shrink-0" style={{ color: 'var(--text-muted)' }} />
                    ) : (
                      <ChevronDown className="h-3.5 w-3.5 shrink-0" style={{ color: 'var(--text-muted)' }} />
                    )}
                    <span
                      className="font-mono-num shrink-0 rounded px-1 py-0.2 text-[9.5px] font-bold"
                      style={{ background: 'var(--accent-soft)', color: 'var(--accent-soft-fg)' }}
                    >
                      组{gIdx + 1}
                    </span>
                    <span
                      onDoubleClick={(e) => {
                        e.stopPropagation()
                        startEditGroup(grp.id, grp.name)
                      }}
                      title={`${grp.name}（双击或右侧铅笔改名）`}
                      className="truncate text-[11px] font-semibold"
                      style={{ color: 'var(--text-primary)' }}
                    >
                      {grp.name}
                    </span>
                    <span className="font-mono-num shrink-0 text-[9.5px]" style={{ color: 'var(--text-muted)' }}>
                      {enabledCount < grp.assetCount ? `${enabledCount}/${grp.assetCount}款` : `${grp.assetCount}款`}
                    </span>
                    {isCollapsed && (
                      <span
                        className="font-mono-num hidden shrink-0 rounded px-1 py-0.2 text-[9px] sm:inline"
                        style={{ background: 'var(--surface-muted)', color: 'var(--text-secondary)' }}
                      >
                        {grp.displayDiameterMm.toFixed(1)}mm
                        {grp.effectiveEyeBaseActive ? `·底${(grp.displayEyeBaseDiameterMm ?? 14).toFixed(0)}` : ''}·
                        {grp.displayDesiredCount}组
                      </span>
                    )}
                  </button>
                  <button
                    type="button"
                    title="重命名此分组"
                    onClick={(e) => {
                      e.stopPropagation()
                      startEditGroup(grp.id, grp.name)
                    }}
                    className="flex h-5 w-5 shrink-0 cursor-pointer items-center justify-center rounded opacity-75 hover:bg-black/10 hover:opacity-100"
                    style={{ color: 'var(--text-secondary)' }}
                  >
                    <Pencil className="h-2.5 w-2.5" />
                  </button>
                  <button
                    type="button"
                    title="将此组全部眼珠存入眼珠库"
                    onClick={(e) => {
                      e.stopPropagation()
                      sendCmd('saveGroupToLibrary', { groupId: grp.id })
                    }}
                    className="flex h-5 w-5 shrink-0 cursor-pointer items-center justify-center rounded opacity-80 hover:bg-black/10 hover:opacity-100"
                    style={{ color: 'var(--accent)' }}
                  >
                    <BookmarkPlus className="h-3 w-3" />
                  </button>
                  <button
                    type="button"
                    data-demo={`group-toggle-${gIdx}`}
                    title={groupEnabled ? '关闭此组（暂不参与排版）' : '打开此组（恢复参与排版）'}
                    onClick={() => sendCmd('setGroupEnabled', { groupId: grp.id, enabled: !groupEnabled })}
                    className="flex h-5 shrink-0 cursor-pointer items-center gap-0.5 rounded px-1.5 text-[9.5px] font-medium transition-colors"
                    style={{
                      background: groupEnabled ? 'var(--accent-soft)' : 'var(--surface-muted)',
                      color: groupEnabled ? 'var(--accent-soft-fg)' : 'var(--text-muted)',
                      border: '1px solid var(--border-subtle)',
                    }}
                  >
                    {groupEnabled ? <Eye className="h-3 w-3" /> : <EyeOff className="h-3 w-3" />}
                    <span>{groupEnabled ? '开启' : '关闭'}</span>
                  </button>
                  <button
                    type="button"
                    title="移除此导入组全部眼珠"
                    onClick={() => sendCmd('removeAssetGroup', { groupId: grp.id })}
                    className="flex h-5 w-5 shrink-0 cursor-pointer items-center justify-center rounded opacity-70 hover:bg-red-500/10 hover:text-red-500 hover:opacity-100"
                    style={{ color: 'var(--text-muted)' }}
                  >
                    <Trash2 className="h-3 w-3" />
                  </button>
                </div>
              )}

              {/* Group Body (Size & Count Batch Controls + Member Assets) — genuinely hidden when collapsed */}
              {!isCollapsed && (
                <>
              {/* Group-Level Size & Count Batch Controls */}
              <div
                className="mt-1.5 space-y-1.5 rounded-lg p-1.5"
                style={{
                  background: isCodex ? 'var(--stage-bg)' : 'var(--surface-muted)',
                  border: isCodex ? 'none' : '1px solid var(--border-subtle)',
                }}
              >
                {/* Group Size Control */}
                <div className="space-y-1">
                  <div className="flex items-center gap-1">
                    <span
                      className="shrink-0 whitespace-nowrap text-[10px] font-medium"
                      style={{ color: 'var(--text-secondary)' }}
                      title="眼柄 / 虹膜图案直径"
                    >
                      眼柄
                    </span>
                    <button
                      type="button"
                      onClick={() => sendCmd('stepGroupDiameter', { groupId: grp.id, delta: -1 })}
                      className="flex h-5 w-5 shrink-0 cursor-pointer items-center justify-center rounded text-[11px] font-bold hover:opacity-80"
                      style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
                    >
                      −
                    </button>
                    <input
                      type="number"
                      min={1}
                      max={200}
                      step={0.5}
                      value={Number(grp.displayDiameterMm.toFixed(1))}
                      onChange={(e) => {
                        const v = Number.parseFloat(e.target.value)
                        if (Number.isFinite(v)) sendCmd('setGroupDiameter', { groupId: grp.id, mm: v })
                      }}
                      className="font-mono-num h-5 w-14 min-w-[3rem] rounded px-1.5 text-center text-[10.5px] font-semibold outline-none"
                      style={{
                        background: 'var(--stage-bg)',
                        border: '1px solid var(--border-subtle)',
                        color: 'var(--text-primary)',
                      }}
                    />
                    <button
                      type="button"
                      onClick={() => sendCmd('stepGroupDiameter', { groupId: grp.id, delta: 1 })}
                      className="flex h-5 w-5 shrink-0 cursor-pointer items-center justify-center rounded text-[11px] font-bold hover:opacity-80"
                      style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
                    >
                      +
                    </button>
                    <span className="font-mono-num text-[9.5px]" style={{ color: 'var(--text-muted)' }}>
                      mm
                    </span>
                    <button
                      type="button"
                      title="恢复本组各自原图 1:1 真实尺寸"
                      onClick={() => sendCmd('restoreGroupOriginalSize', { groupId: grp.id })}
                      className="font-mono-num ml-auto shrink-0 cursor-pointer rounded px-1.5 py-0.5 text-[9.5px] font-semibold hover:opacity-85"
                      style={{ background: 'var(--accent-soft)', color: 'var(--accent-soft-fg)' }}
                    >
                      1:1
                    </button>
                  </div>
                  <div className="flex gap-1">
                    {[10, 12, 14, 16, 18].map((mm) => {
                      const active =
                        Math.abs(grp.minDiameterMm - mm) < 0.05 && Math.abs(grp.maxDiameterMm - mm) < 0.05
                      return (
                        <button
                          key={mm}
                          type="button"
                          data-demo={gIdx === 0 ? `grp0-mm-${mm}` : undefined}
                          onClick={() => sendCmd('setGroupDiameter', { groupId: grp.id, mm })}
                          className="font-mono-num flex-1 cursor-pointer rounded py-0.5 text-[9.5px] font-medium transition-colors hover:opacity-85"
                          style={{
                            background: active ? 'var(--accent)' : 'var(--surface)',
                            color: active ? 'var(--accent-fg)' : 'var(--text-secondary)',
                            border: active ? 'none' : '1px solid var(--border-subtle)',
                          }}
                        >
                          {mm}
                        </button>
                      )
                    })}
                  </div>
                </div>

                {/* Group Eye Base Control */}
                <div className="flex items-center gap-1 pt-1" style={{ borderTop: '1px solid var(--border-subtle)' }}>
                  <span
                    className="shrink-0 whitespace-nowrap text-[10px] font-medium"
                    style={{ color: 'var(--text-secondary)' }}
                    title="同心眼底垫片直径 (mm)"
                  >
                    眼底
                  </span>
                  <button
                    type="button"
                    onClick={() =>
                      sendCmd('setGroupEyeBase', {
                        groupId: grp.id,
                        enabledOverride: !grp.effectiveEyeBaseActive,
                      })
                    }
                    title={grp.effectiveEyeBaseActive ? '点击为本组单独关闭眼底' : '点击为本组单独开启眼底'}
                    className="h-5 shrink-0 cursor-pointer rounded px-1.5 text-[9.5px] font-semibold transition-colors"
                    style={{
                      background: grp.effectiveEyeBaseActive ? 'var(--accent-soft)' : 'var(--surface)',
                      color: grp.effectiveEyeBaseActive ? 'var(--accent-soft-fg)' : 'var(--text-muted)',
                      border: '1px solid var(--border-subtle)',
                    }}
                  >
                    {grp.effectiveEyeBaseActive ? '开' : '关'}
                  </button>
                  <button
                    type="button"
                    onClick={() => sendCmd('stepGroupEyeBaseDiameter', { groupId: grp.id, delta: -1 })}
                    className="flex h-5 w-5 shrink-0 cursor-pointer items-center justify-center rounded text-[11px] font-bold hover:opacity-80"
                    style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
                  >
                    −
                  </button>
                  <input
                    type="number"
                    min={2}
                    max={200}
                    step={0.5}
                    value={Number((grp.displayEyeBaseDiameterMm ?? 14).toFixed(1))}
                    onChange={(e) => {
                      const v = Number.parseFloat(e.target.value)
                      if (Number.isFinite(v)) sendCmd('setGroupEyeBase', { groupId: grp.id, mm: v })
                    }}
                    className="font-mono-num h-5 w-12 min-w-[2.6rem] rounded px-1 text-center text-[10.5px] font-semibold outline-none"
                    style={{
                      background: 'var(--stage-bg)',
                      border: '1px solid var(--border-subtle)',
                      color: 'var(--text-primary)',
                    }}
                  />
                  <button
                    type="button"
                    onClick={() => sendCmd('stepGroupEyeBaseDiameter', { groupId: grp.id, delta: 1 })}
                    className="flex h-5 w-5 shrink-0 cursor-pointer items-center justify-center rounded text-[11px] font-bold hover:opacity-80"
                    style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
                  >
                    +
                  </button>
                  <span className="font-mono-num text-[9.5px]" style={{ color: 'var(--text-muted)' }}>
                    mm
                  </span>
                  {grp.hasEyeBaseOverride && (
                    <button
                      type="button"
                      onClick={() => sendCmd('setGroupEyeBase', { groupId: grp.id, clearOverride: true })}
                      title="恢复跟随右侧全局眼底设置"
                      className="ml-auto shrink-0 cursor-pointer rounded px-1.5 py-0.5 text-[9.5px] font-medium hover:underline"
                      style={{ background: 'var(--surface)', color: 'var(--accent)' }}
                    >
                      全局
                    </button>
                  )}
                </div>

                {/* Group Count Control */}
                <div className="space-y-1 pt-1" style={{ borderTop: '1px solid var(--border-subtle)' }}>
                  <div className="flex items-center gap-1">
                    <span className="shrink-0 whitespace-nowrap text-[10px] font-medium" style={{ color: 'var(--text-secondary)' }}>
                      数量
                    </span>
                    <button
                      type="button"
                      onClick={() => sendCmd('stepGroupCount', { groupId: grp.id, delta: -1 })}
                      className="flex h-5 w-5 shrink-0 cursor-pointer items-center justify-center rounded text-[11px] font-bold hover:opacity-80"
                      style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
                    >
                      −
                    </button>
                    <input
                      type="number"
                      min={1}
                      max={500}
                      value={grp.displayDesiredCount}
                      onChange={(e) => {
                        const n = Number.parseInt(e.target.value, 10)
                        if (Number.isFinite(n)) sendCmd('setGroupCount', { groupId: grp.id, count: n })
                      }}
                      className="font-mono-num h-5 w-14 min-w-[3rem] rounded px-1.5 text-center text-[10.5px] font-semibold outline-none"
                      style={{
                        background: 'var(--stage-bg)',
                        border: '1px solid var(--border-subtle)',
                        color: 'var(--text-primary)',
                      }}
                    />
                    <button
                      type="button"
                      onClick={() => sendCmd('stepGroupCount', { groupId: grp.id, delta: 1 })}
                      className="flex h-5 w-5 shrink-0 cursor-pointer items-center justify-center rounded text-[11px] font-bold hover:opacity-80"
                      style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
                    >
                      +
                    </button>
                    <span className="font-mono-num ml-auto truncate text-[9.5px]" style={{ color: 'var(--text-muted)' }}>
                      {grp.minDesiredCount === grp.maxDesiredCount
                        ? `${grp.minDesiredCount}组/款`
                        : `${grp.minDesiredCount}~${grp.maxDesiredCount}组`}
                    </span>
                  </div>
                  <div className="flex gap-1">
                    {[1, 2, 4, 6, 10].map((cnt) => {
                      const active = grp.minDesiredCount === cnt && grp.maxDesiredCount === cnt
                      return (
                        <button
                          key={cnt}
                          type="button"
                          data-demo={gIdx === 0 ? `grp0-cnt-${cnt}` : undefined}
                          onClick={() => sendCmd('setGroupCount', { groupId: grp.id, count: cnt })}
                          className="font-mono-num flex-1 cursor-pointer rounded py-0.5 text-[9.5px] font-medium transition-colors hover:opacity-85"
                          style={{
                            background: active ? 'var(--surface-active)' : 'var(--surface)',
                            color: active ? 'var(--surface-active-fg)' : 'var(--text-secondary)',
                            border: active ? 'none' : '1px solid var(--border-subtle)',
                          }}
                        >
                          ×{cnt}
                        </button>
                      )
                    })}
                  </div>
                </div>

                {/* Group Weight Quick Row (visible in AUTO_FILL_SINGLE mode) */}
                {!workspace.isMixedBatchMode && (
                  <div
                    className="flex items-center justify-between gap-1 pt-1"
                    style={{ borderTop: '1px solid var(--border-subtle)' }}
                    title="铺满整页时可整体微调本组出现权重，或直接在下方单款卡片调 − / +"
                  >
                    <span className="shrink-0 whitespace-nowrap text-[10px] font-medium" style={{ color: 'var(--text-secondary)' }}>
                      铺满权重
                    </span>
                    <div className="flex items-center gap-1">
                      <button
                        type="button"
                        onClick={() => sendCmd('stepGroupWeight', { groupId: grp.id, delta: -1 })}
                        className="flex h-5 w-5 shrink-0 cursor-pointer items-center justify-center rounded text-[11px] font-bold hover:opacity-80"
                        style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
                        title="整组权重 −1（出现少一点）"
                      >
                        −
                      </button>
                      <button
                        type="button"
                        onClick={() => sendCmd('stepGroupWeight', { groupId: grp.id, delta: 1 })}
                        className="flex h-5 w-5 shrink-0 cursor-pointer items-center justify-center rounded text-[11px] font-bold hover:opacity-80"
                        style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
                        title="整组权重 +1（出现多一点）"
                      >
                        +
                      </button>
                      {workspace.hasCustomWeights && (
                        <button
                          type="button"
                          onClick={() => sendCmd('resetAllWeights')}
                          className="ml-0.5 flex h-5 shrink-0 cursor-pointer items-center gap-0.5 rounded px-1.5 text-[9.5px] font-medium hover:opacity-85"
                          style={{
                            background: 'var(--accent-soft)',
                            color: 'var(--accent-soft-fg)',
                          }}
                          title="把所有眼珠的铺满权重恢复为默认相同比例"
                        >
                          <RotateCcw className="h-2.5 w-2.5" />
                          <span>全归零</span>
                        </button>
                      )}
                    </div>
                  </div>
                )}
              </div>

              {/* Group Member Assets */}
              <div className="mt-1.5 space-y-1.5">
                <AnimatePresence initial={false}>
                  {grp.assets.map((asset) => {
                    const selected = asset.isSelected
                    const assetEnabled = asset.enabled !== false
                    const isBindPicked = bindMode && bindSelectedIds.includes(asset.id)
                    const hasBoundFamily = (asset.colorFamilyMemberCount ?? 0) >= 2 && !!asset.colorFamilyName
                    return (
                      <motion.div
                        key={asset.id}
                        layout
                        initial={{ opacity: 0, y: 4 }}
                        animate={{ opacity: 1, y: 0 }}
                        exit={{ opacity: 0, scale: 0.96 }}
                        transition={{ duration: 0.16 }}
                        onClick={() => {
                          if (bindMode) {
                            toggleBindSelect(asset.id)
                          } else {
                            sendCmd('selectAsset', { assetId: asset.id })
                          }
                        }}
                        className="group cursor-pointer rounded-xl p-2 transition-colors"
                        style={{
                          opacity: assetEnabled ? 1 : 0.52,
                          background: isBindPicked
                            ? 'var(--accent-soft)'
                            : selected
                            ? isCodex
                              ? 'var(--stage-bg)'
                              : 'var(--surface-hover)'
                            : isCodex
                            ? 'rgba(255,255,255,0.45)'
                            : 'var(--stage-bg)',
                          border: isBindPicked
                            ? '1.5px solid var(--accent)'
                            : selected
                            ? isCodex
                              ? '1px solid var(--border-strong)'
                              : '1px solid var(--accent)'
                            : '1px solid var(--border-subtle)',
                        }}
                      >
                        <div className="flex items-start gap-2">
                          {bindMode && (
                            <div
                              className="mt-2.5 flex h-4 w-4 shrink-0 items-center justify-center rounded border"
                              style={{
                                background: isBindPicked ? 'var(--accent)' : 'var(--surface)',
                                borderColor: isBindPicked ? 'var(--accent)' : 'var(--border-strong)',
                                color: 'var(--accent-fg)',
                              }}
                            >
                              {isBindPicked && <Check className="h-3 w-3" />}
                            </div>
                          )}
                          <div
                            className="h-9 w-9 shrink-0 overflow-hidden rounded-full"
                            style={{
                              background: 'var(--surface-muted)',
                              border: '1px solid var(--border-subtle)',
                            }}
                          >
                            {(asset.thumbUrl || asset.leftRenderUrl) && (
                              <img
                                src={asset.thumbUrl || asset.leftRenderUrl}
                                alt={asset.name}
                                className="h-full w-full object-cover"
                              />
                            )}
                          </div>
                          <div className="min-w-0 flex-1">
                            <div className="flex items-center gap-1">
                              <span
                                className="font-mono-num shrink-0 rounded px-1 py-0.2 text-[9.5px] font-bold"
                                style={{
                                  background: selected ? 'var(--accent)' : 'var(--surface-muted)',
                                  color: selected ? 'var(--accent-fg)' : 'var(--text-secondary)',
                                }}
                              >
                                {asset.code}
                              </span>
                              <span className="truncate text-[11.5px] font-semibold">{asset.name}</span>
                              {hasBoundFamily && (
                                <span
                                  className="inline-flex shrink-0 items-center gap-0.5 rounded px-1 py-0.2 text-[9px] font-semibold"
                                  style={{
                                    background: 'var(--surface-muted)',
                                    color: 'var(--text-primary)',
                                    border: '1px solid var(--border-subtle)',
                                  }}
                                  title={`${asset.colorFamilyName}（共 ${asset.colorFamilyMemberCount} 款同色异款，同色分块避让时将紧挨排布）`}
                                >
                                  <span
                                    className="h-1.5 w-1.5 rounded-full"
                                    style={{ background: asset.colorFamilyHex || 'var(--accent)' }}
                                  />
                                  <span>{asset.colorFamilyName}</span>
                                  <button
                                    type="button"
                                    title="移出此同色小组"
                                    onClick={(e) => {
                                      e.stopPropagation()
                                      sendCmd('unbindColorFamilyAsset', { assetId: asset.id })
                                    }}
                                    className="ml-0.5 cursor-pointer rounded opacity-65 hover:text-red-500 hover:opacity-100"
                                  >
                                    <X className="h-2.5 w-2.5" />
                                  </button>
                                </span>
                              )}
                              {!assetEnabled && (
                                <span
                                  className="shrink-0 rounded px-1 py-0.2 text-[9px] font-medium"
                                  style={{ background: 'var(--surface-muted)', color: 'var(--text-muted)' }}
                                >
                                  已关
                                </span>
                              )}
                            </div>
                            <div className="font-mono-num mt-0.5 truncate text-[9.5px]" style={{ color: 'var(--text-secondary)' }}>
                              {asset.sizeSummary}
                            </div>
                            <div className="mt-0.2 truncate text-[9px]" style={{ color: 'var(--text-muted)' }}>
                              {asset.sourceBadge}
                            </div>
                          </div>
                          <div className="flex shrink-0 flex-col gap-0.5">
                            <button
                              type="button"
                              title={assetEnabled ? '关闭此款（暂不参与排版）' : '打开此款（恢复参与排版）'}
                              onClick={(e) => {
                                e.stopPropagation()
                                sendCmd('toggleAssetEnabled', { assetId: asset.id })
                              }}
                              className="flex h-5.5 w-5.5 cursor-pointer items-center justify-center rounded hover:bg-black/10"
                              style={{ color: assetEnabled ? 'var(--accent)' : 'var(--text-muted)' }}
                            >
                              {assetEnabled ? <Eye className="h-3 w-3" /> : <EyeOff className="h-3 w-3" />}
                            </button>
                            <button
                              type="button"
                              title="调色 / 去白底 / 裂变多色"
                              onClick={(e) => {
                                e.stopPropagation()
                                sendCmd('openAssetEdit', { assetId: asset.id })
                              }}
                              className="flex h-5.5 w-5.5 cursor-pointer items-center justify-center rounded hover:bg-black/10"
                              style={{ color: 'var(--text-secondary)' }}
                            >
                              <Layers className="h-3 w-3" />
                            </button>
                            <button
                              type="button"
                              title="存入眼珠库"
                              onClick={(e) => {
                                e.stopPropagation()
                                sendCmd('saveAssetToLibrary', { assetId: asset.id })
                              }}
                              className="flex h-5.5 w-5.5 cursor-pointer items-center justify-center rounded hover:bg-black/10"
                              style={{ color: 'var(--accent)' }}
                            >
                              <BookmarkPlus className="h-3 w-3" />
                            </button>
                            <button
                              type="button"
                              title="移除此素材"
                              onClick={(e) => {
                                e.stopPropagation()
                                sendCmd('removeAsset', { assetId: asset.id })
                              }}
                              className="flex h-5.5 w-5.5 cursor-pointer items-center justify-center rounded opacity-70 hover:bg-red-500/10 hover:text-red-500 hover:opacity-100"
                              style={{ color: 'var(--text-muted)' }}
                            >
                              <Trash2 className="h-3 w-3" />
                            </button>
                          </div>
                        </div>

                        <div className="mt-1.5 flex items-center justify-between gap-1">
                          {workspace.isMixedBatchMode ? (
                            <div
                              className="flex items-center gap-0.5 p-0.5"
                              style={{
                                background: 'var(--surface-muted)',
                                borderRadius: '7px',
                              }}
                            >
                              <button
                                type="button"
                                onClick={(e) => {
                                  e.stopPropagation()
                                  sendCmd('stepAssetCount', { assetId: asset.id, delta: -1 })
                                }}
                                className="flex h-4.5 w-5 cursor-pointer items-center justify-center rounded text-[11px] font-bold hover:bg-black/10"
                              >
                                −
                              </button>
                              <span className="font-mono-num min-w-[32px] text-center text-[10px] font-medium">
                                {asset.desiredCount} 组
                              </span>
                              <button
                                type="button"
                                onClick={(e) => {
                                  e.stopPropagation()
                                  sendCmd('stepAssetCount', { assetId: asset.id, delta: 1 })
                                }}
                                className="flex h-4.5 w-5 cursor-pointer items-center justify-center rounded text-[11px] font-bold hover:bg-black/10"
                              >
                                +
                              </button>
                            </div>
                          ) : (
                            (() => {
                              const wDelta = asset.layoutWeightDelta ?? 0
                              const placedCount = asset.placedUnitCount ?? 0
                              return (
                                <div className="flex min-w-0 items-center gap-1">
                                  <div
                                    className="flex items-center gap-0.5 p-0.5"
                                    style={{
                                      background: wDelta !== 0 ? 'var(--accent-soft)' : 'var(--surface-muted)',
                                      color: wDelta !== 0 ? 'var(--accent-soft-fg)' : 'var(--text-primary)',
                                      borderRadius: '7px',
                                    }}
                                    title="铺满整页权重（+ 出现更多，− 出现更少；点中间恢复默认）"
                                  >
                                    <button
                                      type="button"
                                      disabled={wDelta <= -4}
                                      onClick={(e) => {
                                        e.stopPropagation()
                                        sendCmd('stepAssetWeight', { assetId: asset.id, delta: -1 })
                                      }}
                                      className="flex h-4.5 w-4.5 cursor-pointer items-center justify-center rounded text-[11px] font-bold hover:bg-black/10 disabled:opacity-30"
                                    >
                                      −
                                    </button>
                                    <button
                                      type="button"
                                      onClick={(e) => {
                                        e.stopPropagation()
                                        if (wDelta !== 0) sendCmd('setAssetWeight', { assetId: asset.id, weight: 0 })
                                      }}
                                      className="font-mono-num min-w-[36px] cursor-pointer px-0.5 text-center text-[9.5px] font-semibold"
                                      title={wDelta === 0 ? '默认均等权重' : '点击恢复默认权重 0'}
                                    >
                                      {wDelta === 0 ? '权 默认' : wDelta > 0 ? `权 +${wDelta}` : `权 ${wDelta}`}
                                    </button>
                                    <button
                                      type="button"
                                      disabled={wDelta >= 10}
                                      onClick={(e) => {
                                        e.stopPropagation()
                                        sendCmd('stepAssetWeight', { assetId: asset.id, delta: 1 })
                                      }}
                                      className="flex h-4.5 w-4.5 cursor-pointer items-center justify-center rounded text-[11px] font-bold hover:bg-black/10 disabled:opacity-30"
                                    >
                                      +
                                    </button>
                                  </div>
                                  {placedCount > 0 && (
                                    <span
                                      className="font-mono-num shrink-0 text-[9.5px]"
                                      style={{ color: 'var(--text-muted)' }}
                                      title={`当前整页已排布 ${placedCount} 处`}
                                    >
                                      排{placedCount}
                                    </span>
                                  )}
                                </div>
                              )
                            })()
                          )}

                          <button
                            type="button"
                            onClick={(e) => {
                              e.stopPropagation()
                              sendCmd('openAssetEdit', { assetId: asset.id })
                            }}
                            className="flex shrink-0 cursor-pointer items-center gap-1 whitespace-nowrap rounded-full px-2 py-0.5 text-[9.5px] font-medium transition-colors hover:opacity-85"
                            style={{
                              background: 'var(--accent-soft)',
                              color: 'var(--accent-soft-fg)',
                            }}
                          >
                            <Sparkles className="h-2.5 w-2.5" />
                            <span>调色裂变</span>
                          </button>
                        </div>
                      </motion.div>
                    )
                  })}
                </AnimatePresence>
              </div>
                </>
              )}
            </div>
          )
        })}

        {!workspace.hasAssets && (
          <div className="space-y-2">
            <button
              type="button"
              onClick={() => sendCmd('openImportPicker')}
              className="flex w-full cursor-pointer flex-col items-center justify-center gap-2 rounded-xl border border-dashed py-8 text-center transition-colors hover:opacity-80"
              style={{ borderColor: 'var(--border-strong)', color: 'var(--text-muted)' }}
            >
              <FolderPlus className="h-7 w-7 opacity-60" />
              <div className="px-2 text-xs font-medium">点击或拖入图片 / PSD 眼珠</div>
              <div className="px-2 text-[10.5px]">自动测高去白底 · 多色号自动识别</div>
            </button>
            {libraryCount > 0 && onOpenEyeLibrary && (
              <button
                type="button"
                onClick={onOpenEyeLibrary}
                className="flex w-full cursor-pointer items-center justify-center gap-1.5 rounded-xl px-3 py-2 text-xs font-semibold transition-opacity hover:opacity-85"
                style={{
                  background: 'var(--accent-soft)',
                  color: 'var(--accent-soft-fg)',
                  border: '1px solid var(--border-subtle)',
                }}
              >
                <Library className="h-3.5 w-3.5" />
                <span>从眼珠库导入 ({libraryCount} 款)</span>
              </button>
            )}
          </div>
        )}
      </div>
    </div>
  )
}

export function WorkspacePage({
  workspace,
  catalog,
  effectiveDark,
  uiStyle,
  onOpenEyeLibrary,
}: {
  workspace: WorkspaceStateDto
  catalog: StudioCatalog
  effectiveDark: boolean
  uiStyle: DesktopUiThemeStyle
  onOpenEyeLibrary?: () => void
}) {
  const [promptKind, setPromptKind] = useState<'rename' | 'preset' | null>(null)
  const [quickBatchOpen, setQuickBatchOpen] = useState(false)
  const [showExportSettings, setShowExportSettings] = useState(false)
  const [presetDraftName, setPresetDraftName] = useState('')
  const [presetDraftTag, setPresetDraftTag] = useState('')
  const [presetTagTouched, setPresetTagTouched] = useState(false)
  const [presetDraftTemplate, setPresetDraftTemplate] = useState('{group}-{size}-{tag}')
  const [presetBindExportDir, setPresetBindExportDir] = useState(false)

  const openSavePresetModal = () => {
    const initialTag = workspace.exportTag ?? ''
    setPresetDraftName(initialTag || '水贴')
    setPresetDraftTag(initialTag || '水贴')
    setPresetTagTouched(false)
    setPresetDraftTemplate(workspace.exportNameTemplate || '{group}-{size}-{tag}')
    setPresetBindExportDir(!!workspace.isCustomExportDirectory)
    setPromptKind('preset')
  }

  const exportDirPath = workspace.exportDirectoryPath || ''
  const exportDirShortName =
    exportDirPath.replace(/[\\/]+$/, '').split(/[\\/]/).pop() || 'LumiIris Exports'
  const exportPreview = workspace.exportFileNamePreview || 'LumiIris'
  const exportTemplate = workspace.exportNameTemplate || '{group}-{size}-{tag}'
  const exportTag = workspace.exportTag ?? ''
  const exportBaseOverride = workspace.exportBaseNameOverride ?? ''
  const cfg = workspace.config
  const margins = cfg.margins ?? { top: 8, bottom: 8, left: 8, right: 8 }
  const marginAlign: MarginAlignmentMode = cfg.marginAlignment ?? 'DISTRIBUTE_TO_MARGINS'
  const safeGuard = cfg.safeSpacingGuardEnabled ?? true
  const [splitMargins, setSplitMargins] = useState(
    Math.abs(margins.top - margins.left) > 0.05 || Math.abs(margins.bottom - margins.right) > 0.05
  )
  const guides = cfg.guides ?? {
    cutCircleEnabled: true,
    cutCircleStyle: 'DASHED' as CutLineStyle,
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
  const optical = cfg.opticalCompensation ?? { enabled: false, magnificationFactor: 1.08 }
  const zoneLabel = cfg.zoneLabel ?? {
    enabled: false,
    placement: 'RIGHT_STRIP' as ZoneLabelPlacement,
    reserveBandMm: 12,
    fontSizePt: 18,
    colorArgb: -14799557,
    bold: true,
    prefix: '',
    suffix: '',
    showDividerLine: false,
    customTextByZoneKey: null,
    manualOffsetsByZoneKey: null,
  }
  const zoneLabelHex = `#${((zoneLabel.colorArgb >>> 0) & 0xffffff).toString(16).padStart(6, '0').toUpperCase()}`
  const activeZoneLabels = workspace.currentPage?.zoneLabels ?? []
  const hasZoneManualOffsets =
    !!zoneLabel.manualOffsetsByZoneKey && Object.keys(zoneLabel.manualOffsetsByZoneKey).length > 0
  const eyeBase = cfg.eyeBase ?? {
    enabled: false,
    defaultDiameterMm: 14,
    colorArgb: -1,
    softRimShadowEnabled: true,
    softRimShadowStrength: 0.22,
    softRimShadowColorArgb: -7695194,
    stemGuideEnabled: false,
    stemGuideStyle: 'DASHED' as CutLineStyle,
    stemGuideColorArgb: -1721469813,
  }
  const eyeBaseColorHex = argbToHex6(eyeBase.colorArgb)
  const selectedAsset = workspace.assets.find((a) => a.id === workspace.selectedAssetId) ?? null
  const paperBgMode = workspace.isPaperTransparent ? 'transparent' : workspace.isPaperWhite ? 'white' : 'custom'

  const isCodex = uiStyle === 'CODEX'
  const isClaude = uiStyle === 'CLAUDE_CODE'
  const isAntigravity = uiStyle === 'ANTIGRAVITY'
  const isReui = uiStyle === 'REUI'
  const { dims, leftScale, rightScale, setPanelDimensions, resetPanelDimension } = usePanelDimensions()

  const outerGridClass = isAntigravity
    ? 'grid h-full min-h-0 px-2 pb-1 overflow-hidden'
    : 'grid h-full min-h-0 overflow-hidden'

  const gridColsStyle = isCodex
    ? `1fr 5px ${dims.rightWidth}px`
    : `${dims.leftWidth}px ${isAntigravity ? 8 : 5}px 1fr ${isAntigravity ? 8 : 5}px ${dims.rightWidth}px`

  return (
    <div className={outerGridClass} style={{ gridTemplateColumns: gridColsStyle }}>
      {/* LEFT PANEL: Eye Asset Library (omitted in CODEX because unified into CodexSidebar) */}
      {!isCodex && (
        <>
          <motion.aside
            data-panel-scale="true"
            layoutId="shell-asset-library"
            layout="position"
            transition={SHELL_MORPH_SPRING}
            className={`flex min-h-0 flex-col p-3 ${isAntigravity ? 'antigravity-island overflow-hidden' : ''}`}
            style={
              isAntigravity
                ? { borderRadius: 12, willChange: 'transform', ['--p-scale' as string]: leftScale.toFixed(3) }
                : {
                    background: 'var(--sidebar-bg)',
                    borderRight: '1px solid var(--border-subtle)',
                    borderRadius: 0,
                    willChange: 'transform',
                    ['--p-scale' as string]: leftScale.toFixed(3),
                  }
            }
          >
            <AssetLibraryContent
              workspace={workspace}
              uiStyle={uiStyle}
              onOpenEyeLibrary={onOpenEyeLibrary}
            />
          </motion.aside>
          <PanelResizeHandle
            orientation="vertical"
            onResizeDelta={(dx) => setPanelDimensions({ leftWidth: dims.leftWidth + dx })}
            onReset={() => resetPanelDimension('leftWidth')}
            title="拖动调整左侧素材库宽度与字号（双击恢复默认）"
          />
        </>
      )}

      {/* CENTER PANEL: Canvas (kept stationary & razor-sharp across theme switches) */}
      <section
        className={`flex min-h-0 flex-col overflow-hidden ${isAntigravity ? 'antigravity-island' : ''}`}
        style={
          isAntigravity
            ? { borderRadius: 12 }
            : { background: 'var(--stage-bg)', borderRadius: 0 }
        }
      >
        <div className="min-h-0 flex-1">
          <InteractiveSheetCanvas
            page={workspace.currentPage}
            assets={workspace.assets}
            config={cfg}
            selectedInstanceId={workspace.selectedPlacedInstanceId}
            showSnapGrid={workspace.showSnapGrid}
            hasAssets={workspace.hasAssets}
            hasMultiplePages={workspace.hasMultiplePages}
            currentPageLabel={workspace.currentPageLabel}
            currentPlanSummary={workspace.currentPlanSummary}
            canUndo={workspace.canUndo}
            canRedo={workspace.canRedo}
            effectiveDark={effectiveDark}
            uiStyle={uiStyle}
          />
        </div>
        {(isReui || workspace.isBusy) && (
          <div
            className="flex h-6 shrink-0 items-center justify-between px-3 text-[10.5px]"
            style={{
              borderTop: isCodex || isAntigravity ? 'none' : '1px solid var(--border-subtle)',
              background: isAntigravity ? 'transparent' : 'var(--stage-bg)',
              color: 'var(--text-muted)',
            }}
          >
            <span className="truncate">{workspace.currentPlanSummary}</span>
            {workspace.isBusy && (
              <span className="font-mono-num shrink-0 animate-pulse text-[10.5px]" style={{ color: 'var(--accent)' }}>
                正在处理...
              </span>
            )}
          </div>
        )}
      </section>

      <PanelResizeHandle
        orientation="vertical"
        reverse
        onResizeDelta={(dx) => setPanelDimensions({ rightWidth: dims.rightWidth + dx })}
        onReset={() => resetPanelDimension('rightWidth')}
        title="拖动调整右侧排版参数宽度与字号（双击恢复默认）"
      />

      {/* RIGHT PANEL: 3-Tab Inspector */}
      <motion.aside
        data-panel-scale="true"
        layout="position"
        transition={SHELL_MORPH_SPRING}
        className={`flex min-h-0 flex-col p-3 ${isAntigravity ? 'antigravity-island overflow-hidden' : ''}`}
        style={
          isAntigravity
            ? { borderRadius: 12, willChange: 'transform', ['--p-scale' as string]: rightScale.toFixed(3) }
            : {
                background: isCodex || isClaude ? 'var(--stage-bg)' : 'var(--sidebar-bg)',
                borderLeft: isCodex ? 'none' : '1px solid var(--border-subtle)',
                borderRadius: 0,
                willChange: 'transform',
                ['--p-scale' as string]: rightScale.toFixed(3),
              }
        }
      >
        <div className="mb-2.5">
          <SegmentedControl
            layoutId="inspector-tabs"
            uiStyle={uiStyle}
            value={String(workspace.inspectorTabIndex)}
            onChange={(v) => sendCmd('setInspectorTab', { index: Number(v) })}
            options={[
              { value: '0', label: '排版参数' },
              { value: '1', label: '光学与辅助' },
              { value: '2', label: '预设存档' },
            ]}
          />
        </div>

        <div className="min-h-0 flex-1 space-y-2.5 overflow-y-auto pr-0.5">
          {workspace.inspectorTabIndex === 0 && (
            <>
              <PanelSection title="纸张与印刷色域" uiStyle={uiStyle}>
                <select
                  value={cfg.paperPresetId}
                  onChange={(e) => sendCmd('updateLayoutConfig', { paperPresetId: e.target.value })}
                  className="w-full cursor-pointer px-2.5 py-1.5 text-xs outline-none"
                  style={{
                    background: 'var(--surface-muted)',
                    border: '1px solid var(--border-subtle)',
                    borderRadius: 'var(--radius-control)',
                    color: 'var(--text-primary)',
                  }}
                >
                  {catalog.paperPresets.map((p) => (
                    <option key={p.value} value={p.value}>
                      {p.label}
                    </option>
                  ))}
                </select>

                {workspace.isCustomPaper && (
                  <div className="grid grid-cols-2 gap-2">
                    <div className="flex items-center gap-1 rounded-lg px-2 py-1" style={{ border: '1px solid var(--border-subtle)' }}>
                      <span className="text-[10.5px]" style={{ color: 'var(--text-muted)' }}>宽</span>
                      <input
                        type="number"
                        step="0.5"
                        value={cfg.paperWidthMm}
                        onChange={(e) => sendCmd('updateLayoutConfig', { customPaperWidthMm: Number(e.target.value) || 210 })}
                        className="font-mono-num w-full bg-transparent text-right text-xs outline-none"
                      />
                    </div>
                    <div className="flex items-center gap-1 rounded-lg px-2 py-1" style={{ border: '1px solid var(--border-subtle)' }}>
                      <span className="text-[10.5px]" style={{ color: 'var(--text-muted)' }}>高</span>
                      <input
                        type="number"
                        step="0.5"
                        value={cfg.paperHeightMm}
                        onChange={(e) => sendCmd('updateLayoutConfig', { customPaperHeightMm: Number(e.target.value) || 297 })}
                        className="font-mono-num w-full bg-transparent text-right text-xs outline-none"
                      />
                    </div>
                  </div>
                )}

                <div className="grid grid-cols-2 gap-2">
                  <SegmentedControl
                    layoutId="orient-seg"
                    size="xs"
                    uiStyle={uiStyle}
                    value={cfg.landscapePaper ? 'land' : 'port'}
                    onChange={(v) => sendCmd('updateLayoutConfig', { landscapePaper: v === 'land' })}
                    options={[
                      { value: 'port', label: '竖版' },
                      { value: 'land', label: '横版' },
                    ]}
                  />
                  <SegmentedControl<OutputColorMode>
                    layoutId="color-seg"
                    size="xs"
                    uiStyle={uiStyle}
                    value={cfg.colorMode}
                    onChange={(v) => sendCmd('updateLayoutConfig', { colorMode: v })}
                    options={[
                      { value: 'RGB', label: 'RGB' },
                      { value: 'CMYK', label: 'CMYK' },
                    ]}
                  />
                </div>

                <div className="grid grid-cols-2 gap-2">
                  <select
                    value={cfg.dpi}
                    onChange={(e) => sendCmd('updateLayoutConfig', { dpi: Number(e.target.value) })}
                    className="w-full cursor-pointer px-2 py-1 text-[11.5px] outline-none"
                    style={{
                      background: 'var(--surface-muted)',
                      border: '1px solid var(--border-subtle)',
                      borderRadius: 'var(--radius-control)',
                      color: 'var(--text-primary)',
                    }}
                  >
                    {catalog.dpiOptions.map((d) => (
                      <option key={d.value} value={d.value}>
                        {d.label}
                      </option>
                    ))}
                  </select>
                  <select
                    value={cfg.displayUnit}
                    onChange={(e) => sendCmd('updateLayoutConfig', { displayUnit: e.target.value })}
                    className="w-full cursor-pointer px-2 py-1 text-[11.5px] outline-none"
                    style={{
                      background: 'var(--surface-muted)',
                      border: '1px solid var(--border-subtle)',
                      borderRadius: 'var(--radius-control)',
                      color: 'var(--text-primary)',
                    }}
                  >
                    {catalog.displayUnits.map((u) => (
                      <option key={u.value} value={u.value}>
                        {u.label}
                      </option>
                    ))}
                  </select>
                </div>

                <div className="pt-1" style={{ borderTop: '1px solid var(--border-subtle)' }}>
                  <div className="mb-1.5 flex items-center justify-between gap-2">
                    <span className="text-[11px] font-medium" style={{ color: 'var(--text-secondary)' }}>
                      纸张底色（PNG 跟随）
                    </span>
                    <span
                      className="font-mono-num rounded-full px-2 py-0.5 text-[10px] font-semibold"
                      style={{ background: 'var(--accent-soft)', color: 'var(--accent-soft-fg)' }}
                    >
                      {workspace.paperBackgroundStatusText}
                    </span>
                  </div>
                  <SegmentedControl
                    layoutId="paper-bg-seg"
                    size="xs"
                    uiStyle={uiStyle}
                    value={paperBgMode}
                    onChange={(v) => sendCmd('updateLayoutConfig', { paperBgMode: v })}
                    options={[
                      { value: 'transparent', label: '透明底' },
                      { value: 'white', label: '纯白底' },
                      { value: 'custom', label: '自定义色' },
                    ]}
                  />
                  {workspace.isPaperCustomColor && (
                    <div className="mt-2 flex items-center gap-2">
                      <input
                        type="color"
                        value={workspace.paperBackgroundHex}
                        onChange={(e) => sendCmd('updateLayoutConfig', { paperBackgroundHex: e.target.value })}
                        className="h-7 w-12 cursor-pointer rounded border-0 bg-transparent p-0"
                      />
                      <span className="font-mono-num text-[11px]" style={{ color: 'var(--text-secondary)' }}>
                        {workspace.paperBackgroundHex}
                      </span>
                    </div>
                  )}
                  <div className="mt-1 text-[10.5px]" style={{ color: 'var(--text-muted)' }}>
                    {workspace.paperBackgroundBadgeHint}
                  </div>
                </div>
              </PanelSection>

              <PanelSection title="排列阵型与混排策略" uiStyle={uiStyle}>
                <SegmentedControl<ArrangementMode>
                  layoutId="arr-seg"
                  size="xs"
                  uiStyle={uiStyle}
                  value={cfg.arrangementMode}
                  onChange={(v) => sendCmd('updateLayoutConfig', { arrangementMode: v })}
                  options={[
                    { value: 'GRID', label: '标准网格' },
                    { value: 'HONEYCOMB', label: '高密度蜂窝' },
                  ]}
                />
                <SegmentedControl<LayoutUnitMode>
                  layoutId="unit-seg"
                  size="xs"
                  uiStyle={uiStyle}
                  value={cfg.unitMode}
                  onChange={(v) => sendCmd('updateLayoutConfig', { unitMode: v })}
                  options={[
                    { value: 'SINGLE', label: '单颗独立' },
                    { value: 'PAIR', label: '左右成对' },
                  ]}
                />
                <SegmentedControl<FillStrategy>
                  layoutId="fill-seg"
                  size="xs"
                  uiStyle={uiStyle}
                  value={cfg.fillStrategy}
                  onChange={(v) => sendCmd('updateLayoutConfig', { fillStrategy: v })}
                  options={[
                    { value: 'AUTO_FILL_SINGLE', label: '智能铺满整页' },
                    { value: 'MIXED_BATCH', label: '按列表数量混排' },
                  ]}
                />
                <SegmentedControl<MultiColorOrderMode>
                  layoutId="order-seg"
                  size="xs"
                  uiStyle={uiStyle}
                  value={cfg.multiColorOrderMode}
                  onChange={(v) => sendCmd('updateLayoutConfig', { multiColorOrderMode: v })}
                  options={[
                    { value: 'GROUPED_BLOCKS', label: '同色分块避让' },
                    { value: 'INTERLEAVED', label: '颜色交替混排' },
                  ]}
                />
                <div className="space-y-1">
                  <div
                    className="text-[11px] font-medium"
                    style={{ color: 'var(--text-secondary)' }}
                    title="多素材组同时排版时，每组各自占一块独立区域（如 9mm 在上半/左半、10mm 在下半/右半）"
                  >
                    多组区域分排
                  </div>
                  <SegmentedControl<GroupSplitDirection>
                    layoutId="group-split-seg"
                    size="xs"
                    uiStyle={uiStyle}
                    value={cfg.groupSplitDirection ?? 'TOP_BOTTOM'}
                    onChange={(v) => sendCmd('updateLayoutConfig', { groupSplitDirection: v })}
                    options={[
                      { value: 'TOP_BOTTOM', label: '上下分排' },
                      { value: 'LEFT_RIGHT', label: '左右分排' },
                    ]}
                  />
                </div>
                <ToggleRow
                  label="成对右眼自动水平镜像"
                  checked={cfg.pairRightEyeMirror}
                  onChange={(v) => sendCmd('updateLayoutConfig', { pairRightEyeMirror: v })}
                />
                <ToggleRow
                  label="超出自动分页排布"
                  checked={cfg.autoMultiPage}
                  onChange={(v) => sendCmd('updateLayoutConfig', { autoMultiPage: v })}
                />
              </PanelSection>

              <PanelSection title="物理间距与边距 (mm)" uiStyle={uiStyle}>
                <div className="mb-1.5 grid grid-cols-3 gap-1">
                  {[
                    { id: 'compact', label: '紧凑省纸' },
                    { id: 'standard', label: '标准印刷' },
                    { id: 'spacious', label: '宽裕易裁' },
                  ].map((preset) => (
                    <button
                      key={preset.id}
                      type="button"
                      onClick={() => sendCmd('updateLayoutConfig', { spacingPreset: preset.id })}
                      className="cursor-pointer rounded px-2 py-1 text-[10.5px] font-medium whitespace-nowrap transition-colors hover:opacity-85"
                      style={{
                        background: 'var(--surface-muted)',
                        border: '1px solid var(--border-subtle)',
                        color: 'var(--text-secondary)',
                      }}
                    >
                      {preset.label}
                    </button>
                  ))}
                </div>
                <div className="space-y-1">
                  <div className="text-[11px] font-medium" style={{ color: 'var(--text-secondary)' }}>
                    边距对齐方式
                  </div>
                  <SegmentedControl<MarginAlignmentMode>
                    layoutId="margin-align-seg"
                    size="xs"
                    uiStyle={uiStyle}
                    value={marginAlign}
                    onChange={(v) => sendCmd('updateLayoutConfig', { marginAlignment: v })}
                    options={[
                      { value: 'DISTRIBUTE_TO_MARGINS', label: '贴边匀布' },
                      { value: 'ANCHOR_TOP_LEFT', label: '贴齐左上' },
                      { value: 'CENTER_COMPACT', label: '紧凑居中' },
                    ]}
                  />
                </div>
                <NumericSliderRow
                  label="横向间距"
                  value={cfg.horizontalGapMm}
                  min={0}
                  max={25}
                  step={0.5}
                  onChange={(v) => sendCmd('updateLayoutConfig', { horizontalGapMm: v })}
                />
                <NumericSliderRow
                  label="纵向行距"
                  value={cfg.verticalGapMm}
                  min={0}
                  max={25}
                  step={0.5}
                  onChange={(v) => sendCmd('updateLayoutConfig', { verticalGapMm: v })}
                />
                <NumericSliderRow
                  label="对眼内距"
                  value={cfg.pairInnerGapMm}
                  min={0}
                  max={25}
                  step={0.5}
                  onChange={(v) => sendCmd('updateLayoutConfig', { pairInnerGapMm: v })}
                />
                <div className="pt-1" style={{ borderTop: '1px solid var(--border-subtle)' }}>
                  <div className="mb-1.5 flex items-center justify-between gap-2">
                    <span className="text-[11px] font-medium" style={{ color: 'var(--text-secondary)' }}>
                      纸张边距模式
                    </span>
                    <button
                      type="button"
                      onClick={() => {
                        if (splitMargins) {
                          setSplitMargins(false)
                          sendCmd('updateLayoutConfig', { marginMm: margins.top })
                        } else {
                          setSplitMargins(true)
                        }
                      }}
                      className="cursor-pointer rounded px-2 py-0.5 text-[10.5px] font-medium"
                      style={{
                        background: 'var(--surface-muted)',
                        border: '1px solid var(--border-subtle)',
                        color: 'var(--text-secondary)',
                      }}
                    >
                      {splitMargins ? '上下·左右分开' : '四边统一'}
                    </button>
                  </div>
                  {splitMargins ? (
                    <div className="space-y-1.5">
                      <NumericSliderRow
                        label="上下边距"
                        value={margins.top}
                        min={0}
                        max={30}
                        step={0.5}
                        onChange={(v) => sendCmd('updateLayoutConfig', { marginTopBottomMm: v })}
                      />
                      <NumericSliderRow
                        label="左右边距"
                        value={margins.left}
                        min={0}
                        max={30}
                        step={0.5}
                        onChange={(v) => sendCmd('updateLayoutConfig', { marginLeftRightMm: v })}
                      />
                    </div>
                  ) : (
                    <NumericSliderRow
                      label="纸张边距"
                      value={margins.top}
                      min={0}
                      max={30}
                      step={0.5}
                      onChange={(v) => sendCmd('updateLayoutConfig', { marginMm: v })}
                    />
                  )}
                </div>
                <ToggleRow
                  label="基础安全裁切留白（防填 0 贴死）"
                  checked={safeGuard}
                  onChange={(v) => sendCmd('updateLayoutConfig', { safeSpacingGuardEnabled: v })}
                />
                {safeGuard &&
                  (cfg.horizontalGapMm < 1.5 ||
                    cfg.verticalGapMm < 1.5 ||
                    cfg.pairInnerGapMm < 1.5 ||
                    margins.top < 2 ||
                    margins.bottom < 2 ||
                    margins.left < 2 ||
                    margins.right < 2) && (
                    <div className="text-[10.5px] leading-snug" style={{ color: 'var(--text-muted)' }}>
                      已启用安全保护：实际间距自动保留 ≥1.5mm、边距保留 ≥2.0mm，避免填 0 紧贴；关闭上方开关即可真 0mm。
                    </div>
                  )}
              </PanelSection>

              <PanelSection
                title="同心眼底垫片"
                subtitle={eyeBase.enabled ? `全局默认 ${eyeBase.defaultDiameterMm.toFixed(1)}mm` : '叠在眼柄正下方的底座圆'}
                uiStyle={uiStyle}
                action={
                  <ToggleRow
                    label=""
                    checked={eyeBase.enabled}
                    onChange={(v) => sendCmd('updateLayoutConfig', { eyeBaseEnabled: v })}
                  />
                }
              >
                <div className="space-y-1.5">
                  <div className="flex items-center justify-between gap-2 text-[10.5px]" style={{ color: 'var(--text-muted)' }}>
                    <span>全局眼底直径 (mm)</span>
                    <span className="font-mono-num" style={{ color: 'var(--text-secondary)' }}>
                      {eyeBase.defaultDiameterMm.toFixed(1)} mm
                    </span>
                  </div>
                  <div className="flex items-center gap-1.5">
                    <button
                      type="button"
                      onClick={() =>
                        sendCmd('updateLayoutConfig', {
                          eyeBaseEnabled: true,
                          eyeBaseDefaultDiameterMm: Math.max(2, Number((eyeBase.defaultDiameterMm - 0.5).toFixed(1))),
                        })
                      }
                      className="flex h-7 w-7 shrink-0 cursor-pointer items-center justify-center rounded-lg text-xs font-bold hover:opacity-80"
                      style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
                    >
                      −
                    </button>
                    <input
                      type="number"
                      min={2}
                      max={200}
                      step={0.5}
                      value={Number(eyeBase.defaultDiameterMm.toFixed(1))}
                      onChange={(e) => {
                        const v = Number.parseFloat(e.target.value)
                        if (Number.isFinite(v))
                          sendCmd('updateLayoutConfig', { eyeBaseEnabled: true, eyeBaseDefaultDiameterMm: v })
                      }}
                      className="font-mono-num h-7 min-w-0 flex-1 rounded-lg px-2 text-center text-xs font-semibold outline-none"
                      style={{
                        background: 'var(--surface-muted)',
                        border: '1px solid var(--border-subtle)',
                        color: 'var(--text-primary)',
                      }}
                    />
                    <button
                      type="button"
                      onClick={() =>
                        sendCmd('updateLayoutConfig', {
                          eyeBaseEnabled: true,
                          eyeBaseDefaultDiameterMm: Math.min(200, Number((eyeBase.defaultDiameterMm + 0.5).toFixed(1))),
                        })
                      }
                      className="flex h-7 w-7 shrink-0 cursor-pointer items-center justify-center rounded-lg text-xs font-bold hover:opacity-80"
                      style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
                    >
                      +
                    </button>
                  </div>
                  <div className="flex flex-wrap gap-1">
                    {[10, 12, 14, 16, 18, 20].map((mm) => {
                      const active = eyeBase.enabled && Math.abs(eyeBase.defaultDiameterMm - mm) < 0.05
                      return (
                        <button
                          key={mm}
                          type="button"
                          onClick={() =>
                            sendCmd('updateLayoutConfig', { eyeBaseEnabled: true, eyeBaseDefaultDiameterMm: mm })
                          }
                          className="font-mono-num flex-1 cursor-pointer rounded-full py-0.5 text-[10.5px] font-medium transition-colors"
                          style={{
                            background: active ? 'var(--accent)' : 'var(--surface-muted)',
                            color: active ? 'var(--accent-fg)' : 'var(--text-secondary)',
                            border: active ? 'none' : '1px solid var(--border-subtle)',
                          }}
                        >
                          {mm}
                        </button>
                      )
                    })}
                  </div>
                </div>

                <div className="space-y-1">
                  <div className="flex items-center justify-between text-[10.5px]" style={{ color: 'var(--text-muted)' }}>
                    <span>眼底底色</span>
                    <span className="font-mono-num uppercase">{eyeBaseColorHex}</span>
                  </div>
                  <div className="flex items-center gap-1.5">
                    {EYE_BASE_SWATCHES.map((sw) => {
                      const active = eyeBaseColorHex.toLowerCase() === sw.hex
                      return (
                        <button
                          key={sw.hex}
                          type="button"
                          title={sw.label}
                          onClick={() => sendCmd('updateLayoutConfig', { eyeBaseColorHex: sw.hex })}
                          className="h-6 flex-1 cursor-pointer rounded-lg transition-transform hover:scale-105"
                          style={{
                            background: sw.hex,
                            border: active ? '2px solid var(--accent)' : '1px solid var(--border-strong)',
                          }}
                        />
                      )
                    })}
                    <input
                      type="color"
                      value={eyeBaseColorHex}
                      title="自定义眼底颜色"
                      onChange={(e) => sendCmd('updateLayoutConfig', { eyeBaseColorHex: e.target.value })}
                      className="h-6 w-8 shrink-0 cursor-pointer rounded-md border bg-transparent p-0.5"
                      style={{ borderColor: 'var(--border-subtle)' }}
                    />
                  </div>
                </div>

                <ToggleRow
                  label="立体边缘柔和阴影"
                  checked={eyeBase.softRimShadowEnabled}
                  onChange={(v) => sendCmd('updateLayoutConfig', { eyeBaseSoftRimEnabled: v })}
                />
                {eyeBase.softRimShadowEnabled && (
                  <NumericSliderRow
                    label="柔影浓度"
                    value={eyeBase.softRimShadowStrength}
                    min={0.05}
                    max={0.6}
                    step={0.02}
                    decimals={2}
                    onChange={(v) => sendCmd('updateLayoutConfig', { eyeBaseSoftRimStrength: v })}
                  />
                )}

                <ToggleRow
                  label="眼底中心眼柄定位圈"
                  checked={eyeBase.stemGuideEnabled}
                  onChange={(v) => sendCmd('updateLayoutConfig', { eyeBaseStemGuideEnabled: v })}
                />
                {eyeBase.stemGuideEnabled && (
                  <SegmentedControl<CutLineStyle>
                    layoutId="stem-guide-style"
                    size="xs"
                    uiStyle={uiStyle}
                    value={eyeBase.stemGuideStyle}
                    onChange={(v) => sendCmd('updateLayoutConfig', { eyeBaseStemGuideStyle: v })}
                    options={[
                      { value: 'DASHED', label: '参考虚线' },
                      { value: 'SOLID', label: '细实线' },
                    ]}
                  />
                )}

                <div className="text-[10.5px] leading-snug" style={{ color: 'var(--text-muted)' }}>
                  开启后同心垫在眼柄图案下方，导出 PSD 自动拆分为「眼底垫片层 + 眼柄图案层」独立图层。
                </div>
              </PanelSection>

              {selectedAsset && (
                <PanelSection
                  title="单颗素材精调（眼柄与眼底）"
                  subtitle="快捷选 3~18mm · 手动可调至 100mm"
                  uiStyle={uiStyle}
                  action={
                    <div className="flex items-center gap-2">
                      {selectedAsset.importGroupId &&
                        workspace.assets.filter((a) => a.importGroupId === selectedAsset.importGroupId).length > 1 && (
                          <button
                            type="button"
                            onClick={() =>
                              sendCmd('setGroupDiameter', {
                                groupId: selectedAsset.importGroupId,
                                mm: selectedAsset.nominalDiameterMm,
                              })
                            }
                            className="cursor-pointer text-[11px] font-medium hover:underline"
                            style={{ color: 'var(--accent)' }}
                          >
                            同组设 {selectedAsset.nominalDiameterMm.toFixed(1)}mm
                          </button>
                        )}
                      <button
                        type="button"
                        onClick={() => sendCmd('openBatchResize')}
                        className="cursor-pointer text-[11px] font-medium hover:underline"
                        style={{ color: 'var(--accent)' }}
                      >
                        统一全页尺寸
                      </button>
                    </div>
                  }
                >
                  <input
                    type="range"
                    className="lumi-range w-full"
                    min={3}
                    max={18}
                    step={1}
                    value={Math.min(18, Math.max(3, selectedAsset.nominalDiameterMm))}
                    onChange={(e) => sendCmd('setSelectedDiameter', { mm: Number(e.target.value) })}
                  />
                  <div className="flex flex-wrap gap-1">
                    {catalog.eyeSizePresets.map((p) => {
                      const active = Math.abs(selectedAsset.nominalDiameterMm - p.diameterMm) < 0.05
                      return (
                        <button
                          key={p.diameterMm}
                          type="button"
                          title={p.scaleHint}
                          onClick={() => sendCmd('setSelectedDiameter', { mm: p.diameterMm })}
                          className="font-mono-num cursor-pointer rounded-full px-2 py-0.5 text-[10.5px] font-medium transition-colors"
                          style={{
                            background: active ? 'var(--accent)' : 'var(--surface-muted)',
                            color: active ? 'var(--accent-fg)' : 'var(--text-secondary)',
                            border: active ? 'none' : '1px solid var(--border-subtle)',
                          }}
                        >
                          {p.label}
                        </button>
                      )
                    })}
                  </div>
                  <div className="grid grid-cols-2 gap-2">
                    <div>
                      <div className="mb-1 flex items-center justify-between gap-1 text-[10.5px]" style={{ color: 'var(--text-muted)' }}>
                        <span>眼柄高度 (mm)</span>
                        <button
                          type="button"
                          onClick={() => sendCmd('restoreAssetOriginalSize')}
                          title="按原图 DPI 物理尺寸还原 1:1 高度"
                          className="cursor-pointer rounded px-1.5 py-0.2 text-[10px] font-semibold hover:underline"
                          style={{ color: 'var(--accent)' }}
                        >
                          原尺寸 {(selectedAsset.originalPhysicalHeightMm ?? selectedAsset.nominalDiameterMm).toFixed(1)}mm
                        </button>
                      </div>
                      <input
                        type="number"
                        min={1}
                        max={200}
                        step={0.5}
                        value={Number(selectedAsset.nominalDiameterMm.toFixed(1))}
                        onChange={(e) => {
                          const v = Number.parseFloat(e.target.value)
                          if (Number.isFinite(v)) sendCmd('updateSelectedAsset', { diameterMm: v })
                        }}
                        className="font-mono-num w-full rounded-lg px-2.5 py-1 text-xs outline-none"
                        style={{
                          background: 'var(--surface-muted)',
                          border: '1px solid var(--border-subtle)',
                          color: 'var(--text-primary)',
                        }}
                      />
                    </div>
                    <div>
                      <div className="mb-1 text-[10.5px]" style={{ color: 'var(--text-muted)' }}>
                        旋转角度 (°)
                      </div>
                      <input
                        type="number"
                        min={-180}
                        max={180}
                        step={5}
                        value={Math.round(selectedAsset.rotationDeg)}
                        onChange={(e) => {
                          const v = Number.parseFloat(e.target.value)
                          if (Number.isFinite(v)) sendCmd('updateSelectedAsset', { rotationDeg: v })
                        }}
                        className="font-mono-num w-full rounded-lg px-2.5 py-1 text-xs outline-none"
                        style={{
                          background: 'var(--surface-muted)',
                          border: '1px solid var(--border-subtle)',
                          color: 'var(--text-primary)',
                        }}
                      />
                    </div>
                  </div>
                  <NumericSliderRow
                    label="瞳仁占比"
                    value={selectedAsset.irisRatio}
                    min={0.25}
                    max={0.85}
                    step={0.02}
                    decimals={2}
                    onChange={(v) => sendCmd('updateSelectedAsset', { irisRatio: v })}
                  />
                  <div
                    className="space-y-1.5 rounded-xl p-2"
                    style={{
                      background: 'var(--surface-muted)',
                      border: '1px solid var(--border-subtle)',
                    }}
                  >
                    <div className="flex items-center justify-between gap-1 text-[10.5px]">
                      <span style={{ color: 'var(--text-secondary)' }}>本颗眼底直径 (mm)</span>
                      <span className="font-mono-num text-[10px]" style={{ color: 'var(--text-muted)' }}>
                        {selectedAsset.eyeBaseEnabledOverride === false
                          ? '本颗已关闭'
                          : selectedAsset.eyeBaseDiameterMmOverride != null
                          ? '单颗独立覆盖'
                          : selectedAsset.eyeBaseEnabledOverride === true
                          ? '单颗已开启'
                          : '跟随全局'}
                      </span>
                    </div>
                    <div className="flex items-center gap-1.5">
                      <button
                        type="button"
                        onClick={() =>
                          sendCmd('setAssetEyeBase', {
                            assetId: selectedAsset.id,
                            enabledOverride: !(selectedAsset.effectiveEyeBaseActive ?? false),
                          })
                        }
                        className="h-7 shrink-0 cursor-pointer rounded-lg px-2 text-[11px] font-semibold"
                        style={{
                          background: selectedAsset.effectiveEyeBaseActive ? 'var(--accent)' : 'var(--surface)',
                          color: selectedAsset.effectiveEyeBaseActive ? 'var(--accent-fg)' : 'var(--text-muted)',
                          border: selectedAsset.effectiveEyeBaseActive ? 'none' : '1px solid var(--border-subtle)',
                        }}
                      >
                        {selectedAsset.effectiveEyeBaseActive ? '开启' : '关闭'}
                      </button>
                      <input
                        type="number"
                        min={2}
                        max={200}
                        step={0.5}
                        value={Number((selectedAsset.effectiveEyeBaseDiameterMm ?? eyeBase.defaultDiameterMm).toFixed(1))}
                        onChange={(e) => {
                          const v = Number.parseFloat(e.target.value)
                          if (Number.isFinite(v))
                            sendCmd('setAssetEyeBase', { assetId: selectedAsset.id, mm: v })
                        }}
                        className="font-mono-num h-7 min-w-0 flex-1 rounded-lg px-2 text-center text-xs font-semibold outline-none"
                        style={{
                          background: 'var(--stage-bg)',
                          border: '1px solid var(--border-subtle)',
                          color: 'var(--text-primary)',
                        }}
                      />
                      {(selectedAsset.eyeBaseEnabledOverride != null || selectedAsset.eyeBaseDiameterMmOverride != null) && (
                        <button
                          type="button"
                          onClick={() => sendCmd('setAssetEyeBase', { assetId: selectedAsset.id, clearOverride: true })}
                          className="h-7 shrink-0 cursor-pointer rounded-lg px-2 text-[10.5px] font-medium hover:underline"
                          style={{
                            background: 'var(--surface)',
                            color: 'var(--accent)',
                            border: '1px solid var(--border-subtle)',
                          }}
                        >
                          跟随全局
                        </button>
                      )}
                    </div>
                  </div>
                  {!workspace.isMixedBatchMode && (
                    <div
                      className="space-y-1.5 rounded-xl p-2"
                      style={{
                        background: 'var(--surface-muted)',
                        border: '1px solid var(--border-subtle)',
                      }}
                    >
                      <div className="flex items-center justify-between gap-1 text-[10.5px]">
                        <span style={{ color: 'var(--text-secondary)' }}>铺满整页出现权重</span>
                        <span className="font-mono-num text-[10px]" style={{ color: 'var(--text-muted)' }}>
                          {(selectedAsset.layoutWeightDelta ?? 0) === 0
                            ? `默认 ×1.00 · 排 ${selectedAsset.placedUnitCount ?? 0}`
                            : `${(selectedAsset.layoutWeightDelta ?? 0) > 0 ? '+' : ''}${selectedAsset.layoutWeightDelta} (×${(selectedAsset.effectiveLayoutWeight ?? 1).toFixed(2)}) · 排 ${selectedAsset.placedUnitCount ?? 0}`}
                        </span>
                      </div>
                      <div className="flex items-center gap-1.5">
                        <button
                          type="button"
                          disabled={(selectedAsset.layoutWeightDelta ?? 0) <= -4}
                          onClick={() => sendCmd('stepAssetWeight', { assetId: selectedAsset.id, delta: -1 })}
                          className="h-7 w-9 shrink-0 cursor-pointer rounded-lg text-xs font-bold hover:opacity-80 disabled:opacity-35"
                          style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
                        >
                          −1
                        </button>
                        <div
                          className="font-mono-num flex h-7 flex-1 items-center justify-center rounded-lg text-xs font-semibold"
                          style={{
                            background: 'var(--stage-bg)',
                            border: '1px solid var(--border-subtle)',
                            color: (selectedAsset.layoutWeightDelta ?? 0) !== 0 ? 'var(--accent)' : 'var(--text-primary)',
                          }}
                        >
                          {(selectedAsset.layoutWeightDelta ?? 0) === 0
                            ? '默认权重 (0)'
                            : (selectedAsset.layoutWeightDelta ?? 0) > 0
                            ? `+${selectedAsset.layoutWeightDelta}`
                            : `${selectedAsset.layoutWeightDelta}`}
                        </div>
                        <button
                          type="button"
                          disabled={(selectedAsset.layoutWeightDelta ?? 0) >= 10}
                          onClick={() => sendCmd('stepAssetWeight', { assetId: selectedAsset.id, delta: 1 })}
                          className="h-7 w-9 shrink-0 cursor-pointer rounded-lg text-xs font-bold hover:opacity-80 disabled:opacity-35"
                          style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
                        >
                          +1
                        </button>
                        {(selectedAsset.layoutWeightDelta ?? 0) !== 0 && (
                          <button
                            type="button"
                            onClick={() => sendCmd('setAssetWeight', { assetId: selectedAsset.id, weight: 0 })}
                            className="h-7 shrink-0 cursor-pointer rounded-lg px-2 text-[10.5px] font-medium hover:underline"
                            style={{
                              background: 'var(--surface)',
                              color: 'var(--accent)',
                              border: '1px solid var(--border-subtle)',
                            }}
                          >
                            归零
                          </button>
                        )}
                      </div>
                    </div>
                  )}
                  <ToggleRow
                    label="此素材单颗水平镜像"
                    checked={selectedAsset.mirrorHorizontal}
                    onChange={(v) => sendCmd('updateSelectedAsset', { mirrorHorizontal: v })}
                  />
                </PanelSection>
              )}
            </>
          )}

          {workspace.inspectorTabIndex === 1 && (
            <>
              <PanelSection
                title="玻璃半球光学缩印补偿"
                subtitle={workspace.opticalPreviewText}
                uiStyle={uiStyle}
                action={
                  <ToggleRow
                    label=""
                    checked={optical.enabled}
                    onChange={(v) => sendCmd('updateLayoutConfig', { opticalEnabled: v })}
                  />
                }
              >
                <NumericSliderRow
                  label="放大倍率"
                  value={optical.magnificationFactor}
                  min={1.0}
                  max={1.35}
                  step={0.01}
                  decimals={2}
                  disabled={!optical.enabled}
                  onChange={(v) => sendCmd('updateLayoutConfig', { magnificationFactor: v })}
                />
                <div className="text-[11px] leading-relaxed" style={{ color: 'var(--text-muted)' }}>
                  贴玻璃半球会产生光学放大效果，开启后自动按 target ÷ k 缩印，装眼后精准还原标称毫米直径。
                </div>
              </PanelSection>

              <PanelSection title="裁切辅助线与印前工具" uiStyle={uiStyle}>
                <ToggleRow
                  label="外切模切圆圈线"
                  checked={guides.cutCircleEnabled}
                  onChange={(v) => sendCmd('updateLayoutConfig', { cutCircleEnabled: v })}
                />
                <SegmentedControl<CutLineStyle>
                  layoutId="cut-style-seg"
                  size="xs"
                  uiStyle={uiStyle}
                  value={guides.cutCircleStyle}
                  onChange={(v) => sendCmd('updateLayoutConfig', { cutCircleStyle: v })}
                  options={[
                    { value: 'SOLID', label: '细实线' },
                    { value: 'DASHED', label: '参考虚线' },
                  ]}
                />
                <NumericSliderRow
                  label="外扩出血"
                  value={guides.bleedMm}
                  min={0}
                  max={5}
                  step={0.1}
                  decimals={1}
                  onChange={(v) => sendCmd('updateLayoutConfig', { bleedMm: v })}
                />
                <ToggleRow
                  label="中心十字对准线"
                  checked={guides.crosshairEnabled}
                  onChange={(v) => sendCmd('updateLayoutConfig', { crosshairEnabled: v })}
                />
                <ToggleRow
                  label="内圈瞳仁定位线"
                  checked={guides.irisGuideEnabled}
                  onChange={(v) => sendCmd('updateLayoutConfig', { irisGuideEnabled: v })}
                />
                <ToggleRow
                  label="色号与毫米标注文字"
                  checked={guides.labelEnabled}
                  onChange={(v) => sendCmd('updateLayoutConfig', { labelEnabled: v })}
                />
                <ToggleRow
                  label="底部 50mm 物理校尺条"
                  checked={guides.colorCalibrationBarEnabled}
                  onChange={(v) => sendCmd('updateLayoutConfig', { colorCalibrationBarEnabled: v })}
                />
                <ToggleRow
                  label="打印稿叠加色卡水印"
                  checked={guides.applyShowcaseWatermark}
                  onChange={(v) => sendCmd('updateLayoutConfig', { applyShowcaseWatermark: v })}
                />
              </PanelSection>

              <PanelSection title="留空区域尺寸标号（如 9 / 8）" uiStyle={uiStyle}>
                <ToggleRow
                  label="在留白区标出各尺寸标号"
                  checked={zoneLabel.enabled}
                  onChange={(v) => sendCmd('updateLayoutConfig', { zoneLabelEnabled: v })}
                />
                {zoneLabel.enabled && (
                  <div className="space-y-2.5 pt-1">
                    <div>
                      <div className="mb-1 text-[11px] font-medium" style={{ color: 'var(--text-secondary)' }}>
                        留白方位（自动预留干净空白带，绝不挡眼珠）
                      </div>
                      <div className="grid grid-cols-3 gap-1">
                        {(
                          [
                            ['RIGHT_STRIP', '右侧留空'],
                            ['LEFT_STRIP', '左侧留空'],
                            ['TOP_STRIP', '顶部留空'],
                            ['BOTTOM_STRIP', '底部留空'],
                            ['CORNER_TOP_LEFT', '左上角'],
                            ['CORNER_BOTTOM_RIGHT', '右下角'],
                          ] as const
                        ).map(([pl, lbl]) => {
                          const active = zoneLabel.placement === pl
                          return (
                            <button
                              key={pl}
                              type="button"
                              onClick={() => sendCmd('updateLayoutConfig', { zoneLabelPlacement: pl })}
                              className="cursor-pointer rounded-md px-1.5 py-1 text-[11px] font-medium transition-opacity hover:opacity-90"
                              style={{
                                background: active ? 'var(--accent)' : 'var(--surface-muted)',
                                color: active ? 'var(--accent-fg)' : 'var(--text-primary)',
                                border: active ? '1px solid var(--accent)' : '1px solid var(--border-subtle)',
                              }}
                            >
                              {lbl}
                            </button>
                          )
                        })}
                      </div>
                    </div>

                    <NumericSliderRow
                      label="留白带宽度"
                      value={zoneLabel.reserveBandMm}
                      min={6}
                      max={35}
                      step={1}
                      decimals={0}
                      unit="mm"
                      onChange={(v) => sendCmd('updateLayoutConfig', { zoneLabelReserveBandMm: v })}
                    />

                    <NumericSliderRow
                      label="标号字号"
                      value={zoneLabel.fontSizePt}
                      min={8}
                      max={60}
                      step={1}
                      decimals={0}
                      unit="pt"
                      onChange={(v) => sendCmd('updateLayoutConfig', { zoneLabelFontSizePt: v })}
                    />

                    <div className="grid grid-cols-2 gap-1.5">
                      <div>
                        <div className="mb-0.5 text-[10.5px]" style={{ color: 'var(--text-muted)' }}>
                          前缀（可选，如 恋-）
                        </div>
                        <input
                          type="text"
                          value={zoneLabel.prefix ?? ''}
                          onChange={(e) => sendCmd('updateLayoutConfig', { zoneLabelPrefix: e.target.value })}
                          placeholder="留空只标数字"
                          className="w-full rounded-md px-2 py-1 text-[11.5px] outline-none"
                          style={{
                            background: 'var(--surface-muted)',
                            border: '1px solid var(--border-subtle)',
                            color: 'var(--text-primary)',
                          }}
                        />
                      </div>
                      <div>
                        <div className="mb-0.5 text-[10.5px]" style={{ color: 'var(--text-muted)' }}>
                          后缀（可选，如 mm）
                        </div>
                        <input
                          type="text"
                          value={zoneLabel.suffix ?? ''}
                          onChange={(e) => sendCmd('updateLayoutConfig', { zoneLabelSuffix: e.target.value })}
                          placeholder="如 mm"
                          className="w-full rounded-md px-2 py-1 text-[11.5px] outline-none"
                          style={{
                            background: 'var(--surface-muted)',
                            border: '1px solid var(--border-subtle)',
                            color: 'var(--text-primary)',
                          }}
                        />
                      </div>
                    </div>

                    <div className="flex items-center justify-between gap-2">
                      <span className="text-[11px]" style={{ color: 'var(--text-secondary)' }}>
                        标号颜色
                      </span>
                      <div className="flex items-center gap-1.5">
                        {['#1E293B', '#64748B', '#DC2626', '#2563EB', '#7C3AED'].map((hex) => (
                          <button
                            key={hex}
                            type="button"
                            title={hex}
                            onClick={() => sendCmd('updateLayoutConfig', { zoneLabelColorHex: hex })}
                            className="h-4.5 w-4.5 cursor-pointer rounded-full transition-transform hover:scale-110"
                            style={{
                              background: hex,
                              outline: zoneLabelHex === hex ? '2px solid var(--accent)' : '1px solid rgba(128,128,128,0.35)',
                              outlineOffset: '1px',
                            }}
                          />
                        ))}
                        <input
                          type="color"
                          value={zoneLabelHex}
                          onChange={(e) => sendCmd('updateLayoutConfig', { zoneLabelColorHex: e.target.value.toUpperCase() })}
                          className="h-5 w-6 cursor-pointer rounded border-0 bg-transparent p-0"
                        />
                      </div>
                    </div>

                    <div className="grid grid-cols-2 gap-1.5">
                      <ToggleRow
                        label="粗体"
                        checked={zoneLabel.bold}
                        onChange={(v) => sendCmd('updateLayoutConfig', { zoneLabelBold: v })}
                      />
                      <ToggleRow
                        label="留白参考框"
                        checked={zoneLabel.showDividerLine}
                        onChange={(v) => sendCmd('updateLayoutConfig', { zoneLabelShowDividerLine: v })}
                      />
                    </div>

                    {activeZoneLabels.length > 0 && (
                      <div
                        className="space-y-1.5 rounded-md p-2"
                        style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
                      >
                        <div className="flex items-center justify-between">
                          <span className="text-[10.5px] font-medium" style={{ color: 'var(--text-secondary)' }}>
                            本页区域标号（可改字，也可在画布直接拖动）
                          </span>
                          {hasZoneManualOffsets && (
                            <button
                              type="button"
                              onClick={() => sendCmd('resetZoneLabelOffsets')}
                              className="cursor-pointer rounded px-1.5 py-0.5 text-[10px] font-medium"
                              style={{ background: 'var(--surface)', color: 'var(--accent)' }}
                            >
                              重置位置
                            </button>
                          )}
                        </div>
                        <div className="grid grid-cols-2 gap-1.5">
                          {activeZoneLabels.map((lbl) => (
                            <div key={lbl.zoneKey} className="flex items-center gap-1">
                              <input
                                type="text"
                                defaultValue={lbl.text}
                                key={`${lbl.zoneKey}_${lbl.text}`}
                                onBlur={(e) => {
                                  if (e.target.value.trim() !== lbl.text) {
                                    sendCmd('setZoneLabelCustomText', { zoneKey: lbl.zoneKey, text: e.target.value })
                                  }
                                }}
                                onKeyDown={(e) => {
                                  if (e.key === 'Enter') (e.currentTarget as HTMLInputElement).blur()
                                }}
                                className="w-full rounded px-2 py-0.5 font-mono text-[11.5px] font-semibold outline-none"
                                style={{
                                  background: 'var(--surface)',
                                  border: '1px solid var(--border-subtle)',
                                  color: 'var(--text-primary)',
                                }}
                              />
                            </div>
                          ))}
                        </div>
                      </div>
                    )}
                  </div>
                )}
              </PanelSection>
            </>
          )}

          {workspace.inspectorTabIndex === 2 && (
            <>
              <PanelSection title="当前工程文件管理" uiStyle={uiStyle}>
                <div className="flex items-center justify-between gap-2 text-xs font-medium">
                  <span className="truncate">{workspace.projectName}</span>
                </div>
                <div className="grid grid-cols-2 gap-2">
                  <button
                    type="button"
                    onClick={() => sendCmd('saveProject')}
                    className="cursor-pointer rounded-lg px-2.5 py-1.5 text-xs font-semibold"
                    style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
                  >
                    保存当前工程
                  </button>
                  <button
                    type="button"
                    onClick={() => setPromptKind('rename')}
                    className="cursor-pointer rounded-lg px-2.5 py-1.5 text-xs font-medium"
                    style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
                  >
                    重命名工程
                  </button>
                  <button
                    type="button"
                    onClick={() => sendCmd('openProjectFile')}
                    className="cursor-pointer rounded-lg px-2.5 py-1.5 text-xs font-medium"
                    style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
                  >
                    读取 .lumi 工程
                  </button>
                  <button
                    type="button"
                    onClick={() => sendCmd('exportProjectBundle')}
                    className="cursor-pointer rounded-lg px-2.5 py-1.5 text-xs font-medium"
                    style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
                  >
                    导出 .lumi 工程
                  </button>
                  <button
                    type="button"
                    onClick={() => sendCmd('newProject')}
                    className="col-span-2 cursor-pointer rounded-lg px-2.5 py-1.5 text-xs font-medium"
                    style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
                  >
                    + 新建空白排版工程
                  </button>
                </div>
              </PanelSection>

              <PanelSection
                title="常用排版方案预设"
                uiStyle={uiStyle}
                action={
                  <button
                    type="button"
                    onClick={openSavePresetModal}
                    className="cursor-pointer rounded-lg px-2.5 py-1 text-[11px] font-semibold"
                    style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
                  >
                    + 存为设定
                  </button>
                }
              >
                {workspace.savedPresets.length === 0 ? (
                  <div className="py-4 text-center text-xs" style={{ color: 'var(--text-muted)' }}>
                    暂无保存的排版设定（可存为“水贴”“UV”等并自动带出导出后缀）
                  </div>
                ) : (
                  <div className="space-y-1.5">
                    {workspace.savedPresets.map((p) => (
                      <div
                        key={p.id}
                        className="flex items-center justify-between gap-2 rounded-lg p-2"
                        style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
                      >
                        <div className="min-w-0">
                          <div className="flex items-center gap-1.5">
                            <span className="truncate text-xs font-semibold">{p.name}</span>
                            {p.exportTag && (
                              <span
                                className="shrink-0 rounded px-1.5 py-0.5 text-[9.5px] font-semibold"
                                style={{ background: 'var(--accent-soft)', color: 'var(--accent-soft-fg)' }}
                              >
                                -{p.exportTag}
                              </span>
                            )}
                          </div>
                          <div className="truncate text-[10px]" style={{ color: 'var(--text-muted)' }}>
                            {p.description}
                          </div>
                        </div>
                        <div className="flex shrink-0 items-center gap-1">
                          <button
                            type="button"
                            onClick={() => sendCmd('applyPreset', { id: p.id })}
                            className="cursor-pointer rounded-md px-2 py-1 text-[11px] font-medium"
                            style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
                          >
                            套用
                          </button>
                          <button
                            type="button"
                            onClick={() => sendCmd('deletePreset', { id: p.id })}
                            className="flex h-6 w-6 cursor-pointer items-center justify-center rounded-md text-red-500 hover:bg-red-500/10"
                          >
                            <Trash2 className="h-3 w-3" />
                          </button>
                        </div>
                      </div>
                    ))}
                  </div>
                )}
              </PanelSection>
            </>
          )}
        </div>

        {/* Compact Export Location & Custom Naming Bar */}
        <div
          className="mt-2 rounded-lg px-2 py-1.5"
          style={{
            background: isCodex ? 'var(--surface-muted)' : 'var(--surface)',
            border: isCodex ? 'none' : '1px solid var(--border-subtle)',
          }}
        >
          <div className="flex items-center justify-between gap-1.5">
            <button
              type="button"
              onClick={() => setShowExportSettings((v) => !v)}
              className="flex min-w-0 flex-1 cursor-pointer items-center gap-1 text-left"
              title={`点击展开自定义导出命名与位置（当前导出名：${exportPreview}）`}
            >
              {showExportSettings ? (
                <ChevronDown className="h-3.5 w-3.5 shrink-0" style={{ color: 'var(--text-muted)' }} />
              ) : (
                <ChevronRight className="h-3.5 w-3.5 shrink-0" style={{ color: 'var(--text-muted)' }} />
              )}
              <span className="truncate text-[11px] font-semibold" style={{ color: 'var(--text-primary)' }}>
                {exportPreview}
              </span>
            </button>
            <div className="flex shrink-0 items-center gap-1">
              <button
                type="button"
                onClick={() => sendCmd('pickExportDirectory')}
                title={`更改导出文件夹（当前：${exportDirPath}）`}
                className="flex h-5.5 max-w-[96px] cursor-pointer items-center gap-1 rounded px-1.5 text-[10px] font-medium hover:opacity-85"
                style={{
                  background: workspace.isCustomExportDirectory ? 'var(--accent-soft)' : 'var(--surface-muted)',
                  color: workspace.isCustomExportDirectory ? 'var(--accent-soft-fg)' : 'var(--text-secondary)',
                }}
              >
                <FolderOpen className="h-3 w-3 shrink-0" />
                <span className="truncate">{exportDirShortName}</span>
              </button>
            </div>
          </div>

          {showExportSettings && (
            <div className="mt-2 space-y-2 pt-2" style={{ borderTop: '1px solid var(--border-subtle)' }}>
              {/* Export Directory Row */}
              <div className="space-y-1">
                <div className="flex items-center justify-between text-[10px]" style={{ color: 'var(--text-muted)' }}>
                  <span>导出位置</span>
                  <div className="flex items-center gap-1">
                    <button
                      type="button"
                      onClick={() => sendCmd('pickExportDirectory')}
                      className="cursor-pointer font-semibold hover:underline"
                      style={{ color: 'var(--accent)' }}
                    >
                      换位置
                    </button>
                    <span>·</span>
                    <button
                      type="button"
                      onClick={() => sendCmd('openExportDirectory')}
                      className="cursor-pointer hover:underline"
                    >
                      打开
                    </button>
                    {workspace.isCustomExportDirectory && (
                      <>
                        <span>·</span>
                        <button
                          type="button"
                          onClick={() => sendCmd('resetExportDirectory')}
                          className="cursor-pointer hover:underline"
                        >
                          默认
                        </button>
                      </>
                    )}
                  </div>
                </div>
                <div
                  className="font-mono-num truncate rounded px-2 py-1 text-[10px]"
                  style={{ background: 'var(--stage-bg)', color: 'var(--text-secondary)' }}
                  title={exportDirPath}
                >
                  {exportDirPath}
                </div>
              </div>

              {/* Craft / Preset Tag ({tag}) */}
              <div className="space-y-1">
                <div className="flex items-center justify-between text-[10px]" style={{ color: 'var(--text-muted)' }}>
                  <span>导出后缀标签（如：水贴、UV）</span>
                  {exportTag && (
                    <button
                      type="button"
                      onClick={() => sendCmd('updateExportNaming', { exportTag: '' })}
                      className="cursor-pointer hover:underline"
                    >
                      清空
                    </button>
                  )}
                </div>
                <input
                  type="text"
                  value={exportTag}
                  placeholder="留空则如：列-13；填“水贴”则如：列-13-水贴"
                  onChange={(e) => sendCmd('updateExportNaming', { exportTag: e.target.value })}
                  className="h-6.5 w-full rounded px-2 text-[11px] outline-none"
                  style={{
                    background: 'var(--stage-bg)',
                    border: '1px solid var(--border-subtle)',
                    color: 'var(--text-primary)',
                  }}
                />
                <div className="flex flex-wrap gap-1">
                  {['', '水贴', 'UV', '标准', '白底'].map((presetTag) => {
                    const active = exportTag === presetTag
                    return (
                      <button
                        key={presetTag || '__empty__'}
                        type="button"
                        onClick={() => sendCmd('updateExportNaming', { exportTag: presetTag })}
                        className="cursor-pointer rounded px-1.5 py-0.5 text-[10px] font-medium"
                        style={{
                          background: active ? 'var(--accent)' : 'var(--surface-muted)',
                          color: active ? 'var(--accent-fg)' : 'var(--text-secondary)',
                        }}
                      >
                        {presetTag || '无后缀'}
                      </button>
                    )
                  })}
                </div>
              </div>

              {/* Optional Custom Base Name Override ({group}) */}
              <div className="space-y-1">
                <div className="text-[10px]" style={{ color: 'var(--text-muted)' }}>
                  自定义名称前缀（留空自动取开启的素材组名）
                </div>
                <input
                  type="text"
                  value={exportBaseOverride}
                  placeholder="例如：列（留空自动用当前组名）"
                  onChange={(e) => sendCmd('updateExportNaming', { customBaseName: e.target.value })}
                  className="h-6.5 w-full rounded px-2 text-[11px] outline-none"
                  style={{
                    background: 'var(--stage-bg)',
                    border: '1px solid var(--border-subtle)',
                    color: 'var(--text-primary)',
                  }}
                />
              </div>

              {/* Naming Template & Token Chips */}
              <div className="space-y-1">
                <div className="flex items-center justify-between text-[10px]" style={{ color: 'var(--text-muted)' }}>
                  <span>命名规则模板</span>
                  {exportTemplate !== '{group}-{size}-{tag}' && (
                    <button
                      type="button"
                      onClick={() => sendCmd('updateExportNaming', { template: '{group}-{size}-{tag}' })}
                      className="cursor-pointer hover:underline"
                    >
                      默认规则
                    </button>
                  )}
                </div>
                <input
                  type="text"
                  value={exportTemplate}
                  onChange={(e) => sendCmd('updateExportNaming', { template: e.target.value })}
                  className="font-mono-num h-6.5 w-full rounded px-2 text-[10.5px] outline-none"
                  style={{
                    background: 'var(--stage-bg)',
                    border: '1px solid var(--border-subtle)',
                    color: 'var(--text-primary)',
                  }}
                />
                <div className="flex flex-wrap gap-1">
                  {[
                    { tok: '{group}', label: '+组名' },
                    { tok: '{size}', label: '+尺寸' },
                    { tok: '{tag}', label: '+后缀' },
                    { tok: '{base}', label: '+眼底' },
                    { tok: '{color}', label: '+色彩' },
                    { tok: '{date}', label: '+日期' },
                  ].map((item) => (
                    <button
                      key={item.tok}
                      type="button"
                      onClick={() =>
                        sendCmd('updateExportNaming', {
                          template: exportTemplate ? `${exportTemplate}-${item.tok}` : item.tok,
                        })
                      }
                      className="cursor-pointer rounded px-1.5 py-0.5 text-[9.5px] font-medium"
                      style={{ background: 'var(--surface-muted)', color: 'var(--text-secondary)' }}
                    >
                      {item.label}
                    </button>
                  ))}
                </div>
              </div>

              <button
                type="button"
                onClick={openSavePresetModal}
                className="w-full cursor-pointer rounded-md py-1 text-[10.5px] font-semibold"
                style={{ background: 'var(--accent-soft)', color: 'var(--accent-soft-fg)' }}
              >
                + 保存当前设定与命名方案
              </button>
            </div>
          )}
        </div>

        {/* Sticky Footer Primary Actions */}
        <div className="mt-2.5 space-y-1.5 pt-2" style={{ borderTop: '1px solid var(--border-subtle)' }}>
          <button
            type="button"
            disabled={!workspace.hasAssets}
            title="按多套尺寸清单（如 13、12、10、7+8、4+5）一键批量排版并导出多个文件"
            onClick={() => setQuickBatchOpen(true)}
            className="flex w-full cursor-pointer items-center justify-between gap-1.5 px-3 py-1.5 text-[11.5px] font-semibold transition-opacity hover:opacity-90 disabled:opacity-40"
            style={{
              background: 'var(--accent-soft)',
              color: 'var(--accent-soft-fg)',
              border: '1px solid var(--border-strong)',
              borderRadius: isCodex ? '9999px' : 'var(--radius-control)',
            }}
          >
            <span className="flex items-center gap-1.5 truncate">
              <Zap className="h-3.5 w-3.5 shrink-0" />
              <span className="truncate">快速批排 · 多尺寸一键出图</span>
            </span>
            <span className="shrink-0 font-mono text-[10.5px] opacity-80">
              {(workspace.quickBatch?.jobs ?? []).filter((j) => j.enabled).length || 5} 项
            </span>
          </button>

          <div className="grid grid-cols-2 gap-1.5">
            <button
              type="button"
              disabled={!workspace.hasAssets}
              title={workspace.exportPrintPngTooltip}
              onClick={() => sendCmd('exportPrintPng')}
              className="flex cursor-pointer items-center justify-center gap-1.5 px-2.5 py-1.5 text-[11.5px] font-medium transition-opacity hover:opacity-90 disabled:opacity-40"
              style={{
                background: 'var(--surface)',
                border: '1px solid var(--border-strong)',
                borderRadius: isCodex ? '9999px' : 'var(--radius-control)',
                color: 'var(--text-primary)',
              }}
            >
              <ImageIcon className="h-3.5 w-3.5 shrink-0" />
              <span className="truncate">{workspace.exportPrintPngButtonText}</span>
            </button>
            <button
              type="button"
              disabled={!workspace.hasAssets}
              title={workspace.exportPrintPsdTooltip}
              onClick={() => sendCmd('exportPrintPsd')}
              className="flex cursor-pointer items-center justify-center gap-1.5 px-2.5 py-1.5 text-[11.5px] font-medium transition-opacity hover:opacity-90 disabled:opacity-40"
              style={{
                background: 'var(--surface)',
                border: '1px solid var(--border-strong)',
                borderRadius: isCodex ? '9999px' : 'var(--radius-control)',
                color: 'var(--text-primary)',
              }}
            >
              <Layers className="h-3.5 w-3.5 shrink-0" />
              <span className="truncate">{workspace.exportPrintPsdButtonText ?? '导出 PSD'}</span>
            </button>
            <button
              type="button"
              disabled={!workspace.hasAssets}
              onClick={() => sendCmd('exportPrintPdf')}
              className="flex cursor-pointer items-center justify-center gap-1.5 px-2.5 py-1.5 text-[11.5px] font-medium transition-opacity hover:opacity-90 disabled:opacity-40"
              style={{
                background: 'var(--surface)',
                border: '1px solid var(--border-subtle)',
                borderRadius: isCodex ? '9999px' : 'var(--radius-control)',
                color: 'var(--text-primary)',
              }}
            >
              <FileText className="h-3.5 w-3.5 shrink-0" />
              <span className="truncate">导出 1:1 PDF</span>
            </button>
            <button
              type="button"
              disabled={!workspace.hasAssets}
              onClick={() => sendCmd('triggerSystemPrint')}
              className="flex cursor-pointer items-center justify-center gap-1.5 px-2.5 py-1.5 text-[11.5px] font-semibold transition-opacity hover:opacity-90 disabled:opacity-40"
              style={{
                background: 'var(--accent)',
                color: 'var(--accent-fg)',
                borderRadius: isCodex ? '9999px' : 'var(--radius-control)',
              }}
            >
              <Printer className="h-3.5 w-3.5 shrink-0" />
              <span className="truncate">1:1 打印</span>
            </button>
          </div>
        </div>
      </motion.aside>

      <QuickBatchExportModal
        open={quickBatchOpen}
        workspace={workspace}
        onClose={() => setQuickBatchOpen(false)}
      />

      <TextPromptModal
        open={promptKind === 'rename'}
        title="重命名工程"
        label="请输入新的工程名称："
        initialValue={workspace.projectName}
        onCancel={() => setPromptKind(null)}
        onConfirm={(val) => {
          sendCmd('saveProject', { name: val })
          setPromptKind(null)
        }}
      />
      {promptKind === 'preset' && (
        <div
          className="fixed inset-0 z-50 flex items-center justify-center bg-black/50 p-4 backdrop-blur-sm"
          onClick={() => setPromptKind(null)}
        >
          <div
            className="w-full max-w-md overflow-hidden rounded-2xl shadow-2xl"
            style={{ background: 'var(--surface)', border: '1px solid var(--border-strong)' }}
            onClick={(e) => e.stopPropagation()}
          >
            <div className="flex items-center justify-between px-4 py-3" style={{ borderBottom: '1px solid var(--border-subtle)' }}>
              <span className="font-display text-sm font-semibold">保存排版设定与导出命名</span>
              <button
                type="button"
                onClick={() => setPromptKind(null)}
                className="flex h-6 w-6 cursor-pointer items-center justify-center rounded-md hover:bg-black/10"
                style={{ color: 'var(--text-muted)' }}
              >
                <X className="h-4 w-4" />
              </button>
            </div>
            <div className="space-y-3 p-4">
              <div className="space-y-1">
                <label className="text-xs font-medium" style={{ color: 'var(--text-secondary)' }}>
                  设定名称
                </label>
                <input
                  type="text"
                  autoFocus
                  value={presetDraftName}
                  placeholder="例如：水贴、UV、标准"
                  onChange={(e) => {
                    const v = e.target.value
                    setPresetDraftName(v)
                    if (!presetTagTouched) setPresetDraftTag(v)
                  }}
                  className="h-8.5 w-full rounded-lg px-3 text-xs font-medium outline-none"
                  style={{
                    background: 'var(--stage-bg)',
                    border: '1px solid var(--border-strong)',
                    color: 'var(--text-primary)',
                  }}
                />
              </div>
              <div className="space-y-1">
                <label className="text-xs font-medium" style={{ color: 'var(--text-secondary)' }}>
                  套用此设定时的导出后缀（留空则不加后缀）
                </label>
                <input
                  type="text"
                  value={presetDraftTag}
                  placeholder="如：水贴 -> 导出“列-13-水贴”；留空 -> “列-13”"
                  onChange={(e) => {
                    setPresetTagTouched(true)
                    setPresetDraftTag(e.target.value)
                  }}
                  className="h-8.5 w-full rounded-lg px-3 text-xs outline-none"
                  style={{
                    background: 'var(--stage-bg)',
                    border: '1px solid var(--border-subtle)',
                    color: 'var(--text-primary)',
                  }}
                />
              </div>
              <div className="space-y-1">
                <label className="text-xs font-medium" style={{ color: 'var(--text-secondary)' }}>
                  导出命名规则模板
                </label>
                <input
                  type="text"
                  value={presetDraftTemplate}
                  onChange={(e) => setPresetDraftTemplate(e.target.value)}
                  className="font-mono-num h-8 w-full rounded-lg px-3 text-[11px] outline-none"
                  style={{
                    background: 'var(--stage-bg)',
                    border: '1px solid var(--border-subtle)',
                    color: 'var(--text-primary)',
                  }}
                />
                <div className="text-[10.5px]" style={{ color: 'var(--text-muted)' }}>
                  可用占位符：{'{group}'} 组名、{'{size}'} 尺寸、{'{tag}'} 后缀、{'{base}'} 眼底、{'{color}'} 色彩、{'{date}'} 日期
                </div>
              </div>
              <label className="flex cursor-pointer items-center gap-2 text-xs" style={{ color: 'var(--text-secondary)' }}>
                <input
                  type="checkbox"
                  checked={presetBindExportDir}
                  onChange={(e) => setPresetBindExportDir(e.target.checked)}
                />
                <span className="truncate" title={exportDirPath}>
                  同时绑定当前导出文件夹（{exportDirShortName}）
                </span>
              </label>
            </div>
            <div className="flex justify-end gap-2 px-4 py-3" style={{ borderTop: '1px solid var(--border-subtle)' }}>
              <button
                type="button"
                onClick={() => setPromptKind(null)}
                className="cursor-pointer rounded-lg px-3.5 py-1.5 text-xs font-medium"
                style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
              >
                取消
              </button>
              <button
                type="button"
                disabled={!presetDraftName.trim()}
                onClick={() => {
                  sendCmd('savePreset', {
                    name: presetDraftName.trim(),
                    exportTag: presetDraftTag.trim(),
                    exportNameTemplate: presetDraftTemplate.trim() || '{group}-{size}-{tag}',
                    bindCurrentExportDir: presetBindExportDir,
                  })
                  setPromptKind(null)
                }}
                className="cursor-pointer rounded-lg px-4 py-1.5 text-xs font-semibold disabled:opacity-40"
                style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
              >
                保存设定
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}
