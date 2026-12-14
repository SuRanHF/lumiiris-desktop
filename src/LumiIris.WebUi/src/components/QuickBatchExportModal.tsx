import React, { useEffect, useMemo, useState } from 'react'
import {
  BookmarkPlus,
  Check,
  CheckSquare,
  ChevronDown,
  ChevronRight,
  FolderOpen,
  Minus,
  Plus,
  RotateCcw,
  SlidersHorizontal,
  Square,
  Trash2,
  X,
  Zap,
} from 'lucide-react'
import { sendCmd } from '../bridge'
import { ModalShell, SegmentedControl } from './UiPrimitives'
import type {
  AssetItemDto,
  QuickBatchExportFormat,
  QuickBatchJobDto,
  QuickBatchSplitOverride,
  WorkspaceStateDto,
  ZoneLabelPlacement,
} from '../types'

const MIN_WEIGHT_DELTA = -4
const MAX_WEIGHT_DELTA = 10

const DEFAULT_JOBS: QuickBatchJobDto[] = [
  { id: 'qb_def_13', sizesMm: [13], splitDirectionOverride: 'FOLLOW_CURRENT', enabled: true },
  { id: 'qb_def_12', sizesMm: [12], splitDirectionOverride: 'FOLLOW_CURRENT', enabled: true },
  { id: 'qb_def_10', sizesMm: [10], splitDirectionOverride: 'FOLLOW_CURRENT', enabled: true },
  { id: 'qb_def_7_8', sizesMm: [7, 8], splitDirectionOverride: 'FOLLOW_CURRENT', enabled: true },
  { id: 'qb_def_4_5', sizesMm: [4, 5], splitDirectionOverride: 'FOLLOW_CURRENT', enabled: true },
]

function makeId(prefix = 'qb'): string {
  return `${prefix}_${Math.random().toString(36).slice(2, 10)}`
}

function clampSizeMm(v: number): number {
  if (!Number.isFinite(v)) return 12
  return Math.round(Math.min(100, Math.max(2, v)) * 10) / 10
}

function clampWeight(v: number): number {
  if (!Number.isFinite(v)) return 0
  return Math.max(MIN_WEIGHT_DELTA, Math.min(MAX_WEIGHT_DELTA, Math.round(v)))
}

function formatWeightMultiplier(delta: number): string {
  const d = clampWeight(delta)
  const mult = d >= 0 ? 1 + 0.25 * d : 1 + 0.2 * d
  return `${mult.toFixed(d >= 0 && (d % 4 === 0 || d % 2 === 0) ? 1 : 2)}x`
}

function formatWeightDelta(delta: number): string {
  const d = clampWeight(delta)
  if (d > 0) return `+${d}`
  return String(d)
}

function formatSizeNum(v: number): string {
  const rounded = Math.round(v * 10) / 10
  return Number.isInteger(rounded) ? String(rounded) : rounded.toFixed(1)
}

function getSlotWeights(job: QuickBatchJobDto): number[] {
  return job.sizesMm.map((_, idx) => clampWeight(job.sizeWeightDeltas?.[idx] ?? 0))
}

function compactSlotWeights(weights: number[]): number[] | null {
  return weights.some((w) => w !== 0) ? weights : null
}

function parseQuickSpec(raw: string): QuickBatchJobDto[] {
  const segments = raw
    .split(/[,，、;；\r\n]+/)
    .map((s) => s.trim())
    .filter(Boolean)
  const out: QuickBatchJobDto[] = []
  const tokenRegex = /([0-9]+(?:\.[0-9]+)?)\s*(?:mm|MM)?\s*(?:\(\s*([+-]?[0-9]+)\s*\))?/g
  for (const seg of segments) {
    const sizes: number[] = []
    const weights: number[] = []
    let match: RegExpExecArray | null
    tokenRegex.lastIndex = 0
    while ((match = tokenRegex.exec(seg)) !== null) {
      const parsed = parseFloat(match[1])
      if (Number.isFinite(parsed) && parsed >= 1) {
        sizes.push(clampSizeMm(parsed))
        const w = match[2] !== undefined ? clampWeight(parseInt(match[2], 10)) : 0
        weights.push(w)
        if (sizes.length >= 4) break
      }
    }
    if (sizes.length === 0) continue
    out.push({
      id: makeId('qb'),
      sizesMm: sizes,
      splitDirectionOverride: 'FOLLOW_CURRENT',
      enabled: true,
      sizeWeightDeltas: compactSlotWeights(weights),
    })
    if (out.length >= 32) break
  }
  return out
}

function buildPreviewFileName(
  job: QuickBatchJobDto,
  format: QuickBatchExportFormat,
  template: string,
  groupName: string,
  tag: string,
  colorMode: string,
  dpi: number,
  usedSet: Set<string>,
): string {
  const tpl = template.trim() || '{group}-{size}-{tag}'
  const sorted = [...new Set(job.sizesMm.map((v) => Math.round(v * 10) / 10))].sort((a, b) => a - b)
  const sizeToken =
    sorted.length <= 3
      ? sorted.map(formatSizeNum).join('_')
      : `${formatSizeNum(sorted[0])}~${formatSizeNum(sorted[sorted.length - 1])}`
  const effTag = job.customTagOverride?.trim() || tag.trim()
  const now = new Date()
  const dateToken = `${now.getFullYear()}${String(now.getMonth() + 1).padStart(2, '0')}${String(now.getDate()).padStart(2, '0')}`
  const replaced = tpl.replace(/\{([^{}]+)\}/g, (match, rawKey) => {
    const k = String(rawKey).trim().toLowerCase()
    if (k === 'group' || k === '组名' || k === 'name') return groupName
    if (k === 'size' || k === '尺寸' || k === 'mm') return sizeToken
    if (k === 'tag' || k === '标签' || k === '后缀' || k === '工艺') return effTag
    if (k === 'color' || k === '色彩') return colorMode === 'CMYK' ? 'CMYK' : 'RGB'
    if (k === 'dpi') return `${Math.max(72, dpi)}dpi`
    if (k === 'date' || k === '日期') return dateToken
    if (k === 'preset' || k === '预设' || k === '预设名') return ''
    if (k === 'base' || k === '眼底') return ''
    return match
  })
  const base =
    replaced
      .replace(/[\\/:*?"<>|]+/g, '-')
      .replace(/[-_]{2,}/g, '-')
      .replace(/^[\s._-]+|[\s._-]+$/g, '') || 'LumiIris'
  let unique = base
  let n = 2
  while (usedSet.has(unique.toLowerCase())) {
    unique = `${base}-${n++}`
  }
  usedSet.add(unique.toLowerCase())
  const ext = format === 'PNG' ? 'png' : format === 'PDF' ? 'pdf' : 'psd'
  return `${unique}.${ext}`
}

interface ColorFamilyGroup {
  familyId: string
  name: string
  hex: string
  assets: AssetItemDto[]
}

function AssetWeightEditorGrid({
  assets,
  disabled,
  getEffectiveWeight,
  isOverridden,
  onAdjustAsset,
  onAdjustFamily,
  onResetAll,
  resetLabel,
  emptyHint,
}: {
  assets: AssetItemDto[]
  disabled: boolean
  getEffectiveWeight: (asset: AssetItemDto) => number
  isOverridden: (asset: AssetItemDto) => boolean
  onAdjustAsset: (asset: AssetItemDto, step: number) => void
  onAdjustFamily: (familyAssets: AssetItemDto[], step: number) => void
  onResetAll: () => void
  resetLabel: string
  emptyHint: string
}) {
  const families = useMemo<ColorFamilyGroup[]>(() => {
    const map = new Map<string, ColorFamilyGroup>()
    for (const a of assets) {
      if (!a.colorFamilyId) continue
      const existing = map.get(a.colorFamilyId)
      if (existing) {
        existing.assets.push(a)
      } else {
        map.set(a.colorFamilyId, {
          familyId: a.colorFamilyId,
          name: a.colorFamilyName?.trim() || '同色组',
          hex: a.colorFamilyHex || '#7c3aed',
          assets: [a],
        })
      }
    }
    return Array.from(map.values()).filter((g) => g.assets.length >= 2)
  }, [assets])

  if (assets.length === 0) {
    return (
      <div className="py-2 text-center text-[11px]" style={{ color: 'var(--text-muted)' }}>
        {emptyHint}
      </div>
    )
  }

  return (
    <div className="space-y-2">
      {/* Quick Color-Family Batch Adjust Row (e.g. Red Heart + Red No-Heart together) */}
      {families.length > 0 && (
        <div className="space-y-1">
          <div className="flex items-center justify-between">
            <span className="text-[10.5px] font-medium" style={{ color: 'var(--text-secondary)' }}>
              按同色组一键同调（同色有/无爱心同步增减）
            </span>
          </div>
          <div className="flex flex-wrap gap-1.5">
            {families.map((fam) => {
              const vals = fam.assets.map(getEffectiveWeight)
              const avg = Math.round(vals.reduce((s, v) => s + v, 0) / vals.length)
              const anyMod = fam.assets.some(isOverridden)
              return (
                <div
                  key={fam.familyId}
                  className="flex items-center gap-1 rounded-md px-1.5 py-0.5 text-[10.5px]"
                  style={{
                    background: 'var(--surface)',
                    border: anyMod ? '1px solid var(--accent)' : '1px solid var(--border-subtle)',
                  }}
                >
                  <span
                    className="h-2.5 w-2.5 shrink-0 rounded-full"
                    style={{ background: fam.hex, border: '1px solid rgba(128,128,128,0.35)' }}
                  />
                  <span className="max-w-[74px] truncate font-medium" style={{ color: 'var(--text-primary)' }}>
                    {fam.name}
                  </span>
                  <button
                    type="button"
                    disabled={disabled}
                    onClick={() => onAdjustFamily(fam.assets, -1)}
                    className="flex h-4 w-4 cursor-pointer items-center justify-center rounded hover:opacity-80 disabled:opacity-40"
                    style={{ background: 'var(--surface-muted)', color: 'var(--text-primary)' }}
                  >
                    <Minus className="h-2.5 w-2.5" />
                  </button>
                  <span
                    className="min-w-[20px] text-center font-mono text-[10px] font-semibold"
                    style={{
                      color:
                        avg < 0 ? '#d97706' : avg > 0 ? 'var(--accent)' : 'var(--text-muted)',
                    }}
                  >
                    {formatWeightDelta(avg)}
                  </span>
                  <button
                    type="button"
                    disabled={disabled}
                    onClick={() => onAdjustFamily(fam.assets, 1)}
                    className="flex h-4 w-4 cursor-pointer items-center justify-center rounded hover:opacity-80 disabled:opacity-40"
                    style={{ background: 'var(--surface-muted)', color: 'var(--text-primary)' }}
                  >
                    <Plus className="h-2.5 w-2.5" />
                  </button>
                </div>
              )
            })}
          </div>
        </div>
      )}

      {/* Per-Asset Compact Weight Cards */}
      <div className="flex items-center justify-between">
        <span className="text-[10.5px] font-medium" style={{ color: 'var(--text-secondary)' }}>
          逐款权重微调（范围 -4 ~ +10，负值更少、正值更多）
        </span>
        <button
          type="button"
          disabled={disabled}
          onClick={onResetAll}
          className="flex cursor-pointer items-center gap-1 rounded px-1.5 py-0.5 text-[10.5px] transition-opacity hover:opacity-80 disabled:opacity-40"
          style={{ color: 'var(--text-muted)' }}
        >
          <RotateCcw className="h-2.5 w-2.5" />
          <span>{resetLabel}</span>
        </button>
      </div>

      <div className="grid max-h-[168px] grid-cols-2 gap-1.5 overflow-y-auto pr-0.5 sm:grid-cols-3">
        {assets.map((asset) => {
          const w = getEffectiveWeight(asset)
          const modified = isOverridden(asset)
          return (
            <div
              key={asset.id}
              className="flex items-center gap-1.5 rounded-md px-1.5 py-1"
              style={{
                background: 'var(--surface)',
                border: modified ? '1px solid var(--accent)' : '1px solid var(--border-subtle)',
              }}
            >
              {asset.thumbUrl ? (
                <img
                  src={asset.thumbUrl}
                  alt={asset.name}
                  className="h-6 w-6 shrink-0 rounded-full object-cover"
                  style={{ border: '1px solid var(--border-subtle)' }}
                />
              ) : (
                <div
                  className="flex h-6 w-6 shrink-0 items-center justify-center rounded-full text-[9px] font-semibold"
                  style={{ background: 'var(--surface-muted)', color: 'var(--text-muted)' }}
                >
                  {asset.code}
                </div>
              )}
              <div className="min-w-0 flex-1">
                <div className="truncate text-[10.5px] font-medium" style={{ color: 'var(--text-primary)' }} title={asset.name}>
                  {asset.code} {asset.name}
                </div>
                <div
                  className="font-mono text-[9.5px]"
                  style={{ color: w < 0 ? '#d97706' : w > 0 ? 'var(--accent)' : 'var(--text-muted)' }}
                >
                  {w === 0 ? '默认 1.0x' : `${formatWeightDelta(w)} · ${formatWeightMultiplier(w)}`}
                </div>
              </div>
              <div className="flex shrink-0 items-center gap-0.5">
                <button
                  type="button"
                  disabled={disabled || w <= MIN_WEIGHT_DELTA}
                  onClick={() => onAdjustAsset(asset, -1)}
                  className="flex h-5 w-5 cursor-pointer items-center justify-center rounded hover:opacity-80 disabled:opacity-30"
                  style={{ background: 'var(--surface-muted)', color: 'var(--text-primary)' }}
                >
                  <Minus className="h-3 w-3" />
                </button>
                <button
                  type="button"
                  disabled={disabled || w >= MAX_WEIGHT_DELTA}
                  onClick={() => onAdjustAsset(asset, 1)}
                  className="flex h-5 w-5 cursor-pointer items-center justify-center rounded hover:opacity-80 disabled:opacity-30"
                  style={{ background: 'var(--surface-muted)', color: 'var(--text-primary)' }}
                >
                  <Plus className="h-3 w-3" />
                </button>
              </div>
            </div>
          )
        })}
      </div>
    </div>
  )
}

export function QuickBatchExportModal({
  open,
  workspace,
  onClose,
}: {
  open: boolean
  workspace: WorkspaceStateDto
  onClose: () => void
}) {
  const qb = workspace.quickBatch
  const groups = workspace.assetGroups ?? []

  const [format, setFormat] = useState<QuickBatchExportFormat>('PSD')
  const [sourceGroupId, setSourceGroupId] = useState<string>('ALL_ENABLED')
  const [jobs, setJobs] = useState<QuickBatchJobDto[]>(DEFAULT_JOBS)
  const [globalWeightOverrides, setGlobalWeightOverrides] = useState<Record<string, number>>({})
  const [showGlobalWeights, setShowGlobalWeights] = useState(false)
  const [expandedJobWeightId, setExpandedJobWeightId] = useState<string | null>(null)
  const [specInput, setSpecInput] = useState('')
  const [customBaseName, setCustomBaseName] = useState('')
  const [exportTag, setExportTag] = useState('')
  const [savingPreset, setSavingPreset] = useState(false)
  const [presetNameInput, setPresetNameInput] = useState('')
  const [completedCountBeforeRun, setCompletedCountBeforeRun] = useState<number | null>(null)
  const [justFinished, setJustFinished] = useState(false)

  useEffect(() => {
    if (!open) return
    setFormat(qb?.format ?? 'PSD')
    setJobs(
      qb?.jobs && qb.jobs.length > 0
        ? qb.jobs.map((j) => ({
            ...j,
            sizesMm: [...j.sizesMm],
            sizeWeightDeltas: j.sizeWeightDeltas ? [...j.sizeWeightDeltas] : null,
            assetWeightDeltaOverrides: j.assetWeightDeltaOverrides ? { ...j.assetWeightDeltaOverrides } : null,
          }))
        : DEFAULT_JOBS.map((j) => ({ ...j, sizesMm: [...j.sizesMm] })),
    )
    setSourceGroupId('ALL_ENABLED')
    setGlobalWeightOverrides({})
    setShowGlobalWeights(false)
    setExpandedJobWeightId(null)
    setCustomBaseName(workspace.exportBaseNameOverride ?? '')
    setExportTag(workspace.exportTag ?? '')
    setSpecInput('')
    setSavingPreset(false)
    setPresetNameInput('')
    setJustFinished(false)
    setCompletedCountBeforeRun(null)
    // Only initialize when modal opens
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open])

  useEffect(() => {
    if (!open) return
    if (completedCountBeforeRun !== null && !qb?.isExporting) {
      if ((qb?.lastExportedPaths?.length ?? 0) > 0) {
        setJustFinished(true)
      }
      setCompletedCountBeforeRun(null)
    }
  }, [open, qb?.isExporting, qb?.lastExportedPaths, completedCountBeforeRun])

  const scopedSourceAssets = useMemo<AssetItemDto[]>(() => {
    if (sourceGroupId === 'ALL_ENABLED') {
      return workspace.assets.filter((a) => a.enabled !== false)
    }
    const inGroup = workspace.assets.filter((a) => (a.importGroupId ?? '') === sourceGroupId)
    const enabledInGroup = inGroup.filter((a) => a.enabled !== false)
    return enabledInGroup.length > 0 ? enabledInGroup : inGroup
  }, [workspace.assets, sourceGroupId])

  const resolvedGroupName = useMemo(() => {
    if (customBaseName.trim()) return customBaseName.trim()
    if (sourceGroupId !== 'ALL_ENABLED') {
      const grp = groups.find((g) => g.id === sourceGroupId)
      if (grp?.name) return grp.name
    }
    const enabledNames = Array.from(
      new Set(
        workspace.assets
          .filter((a) => a.enabled !== false)
          .map((a) => (a.importGroupName ?? '默认素材组').trim())
          .filter(Boolean),
      ),
    )
    const filtered = enabledNames.length > 1 ? enabledNames.filter((n) => n !== '默认素材组') : enabledNames
    if (filtered.length === 1) return filtered[0] === '默认素材组' ? workspace.projectName : filtered[0]
    if (filtered.length === 2) return `${filtered[0]}+${filtered[1]}`
    if (filtered.length >= 3) return `${filtered[0]}+${filtered[1]}等${filtered.length}组`
    return workspace.projectName || 'LumiIris'
  }, [customBaseName, sourceGroupId, groups, workspace.assets, workspace.projectName])

  const previewNames = useMemo(() => {
    const used = new Set<string>()
    const map = new Map<string, string>()
    const tpl = workspace.exportNameTemplate ?? '{group}-{size}-{tag}'
    for (const j of jobs) {
      if (!j.enabled) {
        map.set(j.id, '已跳过')
        continue
      }
      map.set(
        j.id,
        buildPreviewFileName(
          j,
          format,
          tpl,
          resolvedGroupName,
          exportTag,
          workspace.config.colorMode,
          workspace.config.dpi,
          used,
        ),
      )
    }
    return map
  }, [jobs, format, workspace.exportNameTemplate, resolvedGroupName, exportTag, workspace.config.colorMode, workspace.config.dpi])

  if (!open) return null

  const isExporting = Boolean(qb?.isExporting)
  const enabledCount = jobs.filter((j) => j.enabled && j.sizesMm.length > 0).length
  const currentSplitLabel = workspace.config.groupSplitDirection === 'LEFT_RIGHT' ? '跟随当前(左右)' : '跟随当前(上下)'
  const exportDir = workspace.exportDirectoryPath || ''
  const exportDirShort = exportDir.split(/[\\/]/).filter(Boolean).slice(-2).join('/') || '默认导出目录'
  const presets = qb?.presets ?? []

  const getGlobalWeightFor = (asset: AssetItemDto): number => {
    if (Object.prototype.hasOwnProperty.call(globalWeightOverrides, asset.id)) {
      return clampWeight(globalWeightOverrides[asset.id])
    }
    return clampWeight(asset.layoutWeightDelta ?? 0)
  }

  const globalOverrideCount = scopedSourceAssets.filter((a) => getGlobalWeightFor(a) !== 0).length

  const syncDraft = (nextFmt: QuickBatchExportFormat, nextJobs: QuickBatchJobDto[]) => {
    sendCmd('updateQuickBatchDraft', { format: nextFmt, jobs: nextJobs })
  }

  const updateJobs = (updater: (prev: QuickBatchJobDto[]) => QuickBatchJobDto[]) => {
    setJustFinished(false)
    setJobs((prev) => {
      const next = updater(prev)
      syncDraft(format, next)
      return next
    })
  }

  const handleFormatChange = (nextFmt: QuickBatchExportFormat) => {
    setFormat(nextFmt)
    setJustFinished(false)
    syncDraft(nextFmt, jobs)
  }

  const handleApplySpec = (mode: 'replace' | 'append') => {
    const parsed = parseQuickSpec(specInput)
    if (parsed.length === 0) return
    updateJobs((prev) => (mode === 'replace' ? parsed : [...prev, ...parsed].slice(0, 32)))
    setSpecInput('')
  }

  const handleAddSingle = () => {
    updateJobs((prev) => [
      ...prev,
      { id: makeId('qb'), sizesMm: [14], splitDirectionOverride: 'FOLLOW_CURRENT', enabled: true },
    ])
  }

  const handleAddCombo = () => {
    updateJobs((prev) => [
      ...prev,
      { id: makeId('qb'), sizesMm: [4, 5, 6], splitDirectionOverride: 'FOLLOW_CURRENT', enabled: true },
    ])
  }

  const handleSizeChange = (jobId: string, sizeIdx: number, rawVal: string) => {
    const parsed = parseFloat(rawVal)
    if (!Number.isFinite(parsed)) return
    updateJobs((prev) =>
      prev.map((j) => {
        if (j.id !== jobId) return j
        const nextSizes = [...j.sizesMm]
        nextSizes[sizeIdx] = clampSizeMm(parsed)
        return { ...j, sizesMm: nextSizes }
      }),
    )
  }

  const handleSlotWeightStep = (jobId: string, sizeIdx: number, step: number) => {
    updateJobs((prev) =>
      prev.map((j) => {
        if (j.id !== jobId) return j
        const weights = getSlotWeights(j)
        weights[sizeIdx] = clampWeight(weights[sizeIdx] + step)
        return { ...j, sizeWeightDeltas: compactSlotWeights(weights) }
      }),
    )
  }

  const handleAddSizeToJob = (jobId: string) => {
    updateJobs((prev) =>
      prev.map((j) => {
        if (j.id !== jobId || j.sizesMm.length >= 4) return j
        const last = j.sizesMm[j.sizesMm.length - 1] ?? 8
        const suggested = clampSizeMm(last >= 12 ? last - 1 : last + 1)
        const nextWeights = [...getSlotWeights(j), 0]
        return {
          ...j,
          sizesMm: [...j.sizesMm, suggested],
          sizeWeightDeltas: compactSlotWeights(nextWeights),
        }
      }),
    )
  }

  const handleRemoveSizeFromJob = (jobId: string, sizeIdx: number) => {
    updateJobs((prev) =>
      prev.map((j) => {
        if (j.id !== jobId || j.sizesMm.length <= 1) return j
        const nextSizes = j.sizesMm.filter((_, idx) => idx !== sizeIdx)
        const nextWeights = getSlotWeights(j).filter((_, idx) => idx !== sizeIdx)
        return {
          ...j,
          sizesMm: nextSizes,
          sizeWeightDeltas: nextSizes.length > 1 ? compactSlotWeights(nextWeights) : null,
        }
      }),
    )
  }

  const handleAdjustGlobalAssets = (targets: AssetItemDto[], step: number) => {
    setJustFinished(false)
    setGlobalWeightOverrides((prev) => {
      const next = { ...prev }
      for (const a of targets) {
        const cur = Object.prototype.hasOwnProperty.call(next, a.id) ? next[a.id] : (a.layoutWeightDelta ?? 0)
        next[a.id] = clampWeight(cur + step)
      }
      return next
    })
  }

  const handleResetGlobalWeights = () => {
    setJustFinished(false)
    const zeroMap: Record<string, number> = {}
    for (const a of scopedSourceAssets) {
      if ((a.layoutWeightDelta ?? 0) !== 0) zeroMap[a.id] = 0
    }
    setGlobalWeightOverrides(zeroMap)
  }

  const handleAdjustJobAssets = (jobId: string, targets: AssetItemDto[], step: number) => {
    updateJobs((prev) =>
      prev.map((j) => {
        if (j.id !== jobId) return j
        const nextOverrides: Record<string, number> = { ...(j.assetWeightDeltaOverrides ?? {}) }
        for (const a of targets) {
          const cur = Object.prototype.hasOwnProperty.call(nextOverrides, a.id)
            ? nextOverrides[a.id]
            : getGlobalWeightFor(a)
          const updated = clampWeight(cur + step)
          if (updated === getGlobalWeightFor(a)) {
            delete nextOverrides[a.id]
          } else {
            nextOverrides[a.id] = updated
          }
        }
        return {
          ...j,
          assetWeightDeltaOverrides: Object.keys(nextOverrides).length > 0 ? nextOverrides : null,
        }
      }),
    )
  }

  const handleResetJobAssetWeights = (jobId: string) => {
    updateJobs((prev) =>
      prev.map((j) => (j.id === jobId ? { ...j, assetWeightDeltaOverrides: null } : j)),
    )
  }

  const handleStartBatch = () => {
    if (isExporting || enabledCount === 0) return
    setJustFinished(false)
    setCompletedCountBeforeRun(qb?.lastExportedPaths?.length ?? 0)
    sendCmd('executeQuickBatchExport', {
      format,
      sourceGroupId,
      jobs,
      customBaseName,
      exportTag,
      globalAssetWeightOverrides: Object.keys(globalWeightOverrides).length > 0 ? globalWeightOverrides : undefined,
    })
  }

  const handleSavePreset = () => {
    const name = presetNameInput.trim()
    if (!name || jobs.length === 0) return
    sendCmd('saveQuickBatchPreset', { name, format, jobs })
    setSavingPreset(false)
    setPresetNameInput('')
  }

  const progressPct =
    qb && qb.progressTotal > 0 ? Math.min(100, Math.round((qb.progressCurrent / qb.progressTotal) * 100)) : 0

  return (
    <ModalShell
      open={open}
      title="快速批排 · 多尺寸一键导出"
      subtitle={`${workspace.config.colorMode === 'CMYK' ? 'CMYK/8 四色印刷' : 'RGB/8'} · ${workspace.config.dpi} DPI · 支持同页尺寸组权重与单款颜色权重`}
      widthClass="max-w-[760px]"
      onClose={() => {
        if (!isExporting) onClose()
      }}
      footer={
        <div className="flex w-full items-center justify-between gap-2">
          <span className="text-[11px]" style={{ color: 'var(--text-muted)' }}>
            直接存入导出目录，不会改动当前画布上的眼珠尺寸与排版
          </span>
          <div className="flex items-center gap-2">
            <button
              type="button"
              disabled={isExporting}
              onClick={onClose}
              className="cursor-pointer rounded-md px-3 py-1.5 text-[12px] font-medium disabled:opacity-40"
              style={{
                background: 'var(--surface-muted)',
                color: 'var(--text-secondary)',
              }}
            >
              关闭
            </button>
            <button
              type="button"
              disabled={isExporting || enabledCount === 0 || !workspace.hasAssets}
              onClick={handleStartBatch}
              className="flex cursor-pointer items-center gap-1.5 rounded-md px-4 py-1.5 text-[12px] font-semibold transition-opacity hover:opacity-90 disabled:opacity-40"
              style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
            >
              <Zap className="h-3.5 w-3.5" />
              <span>
                {isExporting
                  ? `导出中 (${qb?.progressCurrent ?? 0}/${qb?.progressTotal ?? enabledCount})`
                  : `一键批量导出（${enabledCount} 项 ${format}）`}
              </span>
            </button>
          </div>
        </div>
      }
    >
      <div className="space-y-3.5">
        {/* Source Scope + Format + Output Dir */}
        <div className="grid grid-cols-12 gap-2.5">
          <div className="col-span-5">
            <div className="mb-1 text-[11px] font-medium" style={{ color: 'var(--text-secondary)' }}>
              蓝本素材范围
            </div>
            <select
              disabled={isExporting}
              value={sourceGroupId}
              onChange={(e) => setSourceGroupId(e.target.value)}
              className="w-full rounded-md px-2.5 py-1.5 text-[12px] outline-none"
              style={{
                background: 'var(--surface-muted)',
                border: '1px solid var(--border-subtle)',
                color: 'var(--text-primary)',
              }}
            >
              <option value="ALL_ENABLED">
                全部已启用素材（{workspace.assets.filter((a) => a.enabled !== false).length} 款）
              </option>
              {groups.map((g) => (
                <option key={g.id} value={g.id}>
                  仅用组：{g.name}（{g.assetCount} 款）
                </option>
              ))}
            </select>
          </div>

          <div className="col-span-4">
            <div className="mb-1 text-[11px] font-medium" style={{ color: 'var(--text-secondary)' }}>
              导出格式
            </div>
            <SegmentedControl<QuickBatchExportFormat>
              layoutId="quick-batch-format"
              value={format}
              onChange={handleFormatChange}
              options={[
                { value: 'PSD', label: 'PSD' },
                { value: 'PNG', label: 'PNG' },
                { value: 'PDF', label: 'PDF' },
              ]}
            />
          </div>

          <div className="col-span-3">
            <div className="mb-1 text-[11px] font-medium" style={{ color: 'var(--text-secondary)' }}>
              保存位置
            </div>
            <button
              type="button"
              disabled={isExporting}
              title={exportDir}
              onClick={() => sendCmd('pickExportDirectory')}
              className="flex w-full min-w-0 cursor-pointer items-center gap-1 rounded-md px-2 py-1.5 text-[11.5px] transition-opacity hover:opacity-90"
              style={{
                background: 'var(--surface-muted)',
                border: '1px solid var(--border-subtle)',
                color: 'var(--text-primary)',
              }}
            >
              <FolderOpen className="h-3.5 w-3.5 shrink-0" style={{ color: 'var(--text-muted)' }} />
              <span className="truncate">{exportDirShort}</span>
            </button>
          </div>
        </div>

        {/* Base Name & Craft Tag Override */}
        <div className="grid grid-cols-2 gap-2.5">
          <div>
            <div className="mb-1 text-[11px] font-medium" style={{ color: 'var(--text-secondary)' }}>
              导出名称前缀（留空自动用组名：{resolvedGroupName}）
            </div>
            <input
              type="text"
              disabled={isExporting}
              value={customBaseName}
              onChange={(e) => setCustomBaseName(e.target.value)}
              placeholder={resolvedGroupName}
              className="w-full rounded-md px-2.5 py-1.5 text-[12px] outline-none"
              style={{
                background: 'var(--surface-muted)',
                border: '1px solid var(--border-subtle)',
                color: 'var(--text-primary)',
              }}
            />
          </div>
          <div>
            <div className="mb-1 text-[11px] font-medium" style={{ color: 'var(--text-secondary)' }}>
              导出后缀标签（如：水贴、UV，留空不加）
            </div>
            <input
              type="text"
              disabled={isExporting}
              value={exportTag}
              onChange={(e) => setExportTag(e.target.value)}
              placeholder="如：UV、水贴"
              className="w-full rounded-md px-2.5 py-1.5 text-[12px] outline-none"
              style={{
                background: 'var(--surface-muted)',
                border: '1px solid var(--border-subtle)',
                color: 'var(--text-primary)',
              }}
            />
          </div>
        </div>

        {/* Zone Label Quick Toggle Bar for Batch Sheets */}
        <div
          className="flex flex-wrap items-center justify-between gap-2 rounded-lg px-3 py-2"
          style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
        >
          <label className="flex cursor-pointer items-center gap-2 text-[11.5px] font-medium" style={{ color: 'var(--text-primary)' }}>
            <input
              type="checkbox"
              disabled={isExporting}
              checked={Boolean(workspace.config.zoneLabel?.enabled)}
              onChange={(e) => sendCmd('updateLayoutConfig', { zoneLabelEnabled: e.target.checked })}
              className="h-3.5 w-3.5 accent-[var(--accent)]"
            />
            <span>每张自动留空标号（如 9+8 自动在空白标 9 和 8）</span>
          </label>
          {workspace.config.zoneLabel?.enabled && (
            <select
              disabled={isExporting}
              value={workspace.config.zoneLabel.placement ?? 'RIGHT_STRIP'}
              onChange={(e) =>
                sendCmd('updateLayoutConfig', { zoneLabelPlacement: e.target.value as ZoneLabelPlacement })
              }
              className="rounded px-2 py-0.5 text-[11px] outline-none"
              style={{
                background: 'var(--surface)',
                border: '1px solid var(--border-subtle)',
                color: 'var(--text-primary)',
              }}
            >
              <option value="RIGHT_STRIP">右侧留空</option>
              <option value="LEFT_STRIP">左侧留空</option>
              <option value="TOP_STRIP">顶部留空</option>
              <option value="BOTTOM_STRIP">底部留空</option>
              <option value="CORNER_TOP_LEFT">左上角留空</option>
              <option value="CORNER_BOTTOM_RIGHT">右下角留空</option>
            </select>
          )}
        </div>

        {/* Saved Presets Bar */}
        <div
          className="rounded-lg p-2.5"
          style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
        >
          <div className="mb-1.5 flex items-center justify-between gap-2">
            <span className="text-[11px] font-medium" style={{ color: 'var(--text-secondary)' }}>
              快速批排方案（含尺寸组权重，自动记住上次清单）
            </span>
            {!savingPreset ? (
              <button
                type="button"
                disabled={isExporting || jobs.length === 0}
                onClick={() => setSavingPreset(true)}
                className="flex cursor-pointer items-center gap-1 rounded px-2 py-0.5 text-[11px] font-medium transition-opacity hover:opacity-85 disabled:opacity-40"
                style={{ background: 'var(--accent-soft)', color: 'var(--accent-soft-fg)' }}
              >
                <BookmarkPlus className="h-3 w-3" />
                <span>存为方案</span>
              </button>
            ) : (
              <div className="flex items-center gap-1">
                <input
                  type="text"
                  autoFocus
                  value={presetNameInput}
                  onChange={(e) => setPresetNameInput(e.target.value)}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter') handleSavePreset()
                    if (e.key === 'Escape') setSavingPreset(false)
                  }}
                  placeholder="输入方案名（如：常用小号）"
                  className="w-40 rounded px-2 py-0.5 text-[11px] outline-none"
                  style={{
                    background: 'var(--surface)',
                    border: '1px solid var(--border-strong)',
                    color: 'var(--text-primary)',
                  }}
                />
                <button
                  type="button"
                  onClick={handleSavePreset}
                  className="cursor-pointer rounded px-2 py-0.5 text-[11px] font-semibold"
                  style={{ background: 'var(--accent)', color: 'var(--accent-fg)' }}
                >
                  保存
                </button>
                <button
                  type="button"
                  onClick={() => setSavingPreset(false)}
                  className="cursor-pointer rounded px-1.5 py-0.5 text-[11px]"
                  style={{ color: 'var(--text-muted)' }}
                >
                  取消
                </button>
              </div>
            )}
          </div>

          <div className="flex flex-wrap items-center gap-1.5">
            <button
              type="button"
              disabled={isExporting}
              onClick={() => {
                const fresh = DEFAULT_JOBS.map((j) => ({ ...j, id: makeId('qb'), sizesMm: [...j.sizesMm] }))
                updateJobs(() => fresh)
              }}
              className="cursor-pointer rounded-md px-2 py-1 text-[11px] font-medium transition-opacity hover:opacity-85"
              style={{
                background: 'var(--surface)',
                border: '1px solid var(--border-subtle)',
                color: 'var(--text-primary)',
              }}
            >
              默认五连套（13 / 12 / 10 / 7+8 / 4+5）
            </button>

            {presets.map((p) => (
              <div
                key={p.id}
                className="flex items-center rounded-md"
                style={{ background: 'var(--surface)', border: '1px solid var(--border-subtle)' }}
              >
                <button
                  type="button"
                  disabled={isExporting}
                  onClick={() => {
                    setFormat(p.format)
                    const loaded = p.jobs.map((j) => ({
                      ...j,
                      id: makeId('qb'),
                      sizesMm: [...j.sizesMm],
                      sizeWeightDeltas: j.sizeWeightDeltas ? [...j.sizeWeightDeltas] : null,
                      assetWeightDeltaOverrides: j.assetWeightDeltaOverrides ? { ...j.assetWeightDeltaOverrides } : null,
                    }))
                    setJobs(loaded)
                    syncDraft(p.format, loaded)
                  }}
                  className="cursor-pointer px-2 py-1 text-[11px] font-medium transition-opacity hover:opacity-85"
                  style={{ color: 'var(--text-primary)' }}
                >
                  {p.name}（{p.jobs.length}项）
                </button>
                <button
                  type="button"
                  disabled={isExporting}
                  title="删除此方案"
                  onClick={() => sendCmd('deleteQuickBatchPreset', { presetId: p.id })}
                  className="cursor-pointer pr-1.5 pl-0.5 text-[11px] transition-opacity hover:opacity-80"
                  style={{ color: 'var(--text-muted)' }}
                >
                  <X className="h-3 w-3" />
                </button>
              </div>
            ))}
          </div>
        </div>

        {/* Global Batch Color/Asset Weights Collapsible */}
        <div
          className="rounded-lg"
          style={{ background: 'var(--surface-muted)', border: '1px solid var(--border-subtle)' }}
        >
          <button
            type="button"
            onClick={() => setShowGlobalWeights((v) => !v)}
            className="flex w-full cursor-pointer items-center justify-between px-3 py-2 text-left"
          >
            <div className="flex items-center gap-1.5">
              {showGlobalWeights ? (
                <ChevronDown className="h-3.5 w-3.5" style={{ color: 'var(--text-muted)' }} />
              ) : (
                <ChevronRight className="h-3.5 w-3.5" style={{ color: 'var(--text-muted)' }} />
              )}
              <SlidersHorizontal className="h-3.5 w-3.5" style={{ color: 'var(--accent)' }} />
              <span className="text-[11.5px] font-medium" style={{ color: 'var(--text-primary)' }}>
                整批通用款式/颜色权重（对所有条目生效）
              </span>
              {globalOverrideCount > 0 && (
                <span
                  className="rounded px-1.5 py-0.5 font-mono text-[10px] font-semibold"
                  style={{ background: 'var(--accent-soft)', color: 'var(--accent-soft-fg)' }}
                >
                  已调 {globalOverrideCount} 款
                </span>
              )}
            </div>
            <span className="text-[10.5px]" style={{ color: 'var(--text-muted)' }}>
              {showGlobalWeights ? '收起' : '展开调节'}
            </span>
          </button>

          {showGlobalWeights && (
            <div className="px-3 pb-3 pt-1" style={{ borderTop: '1px solid var(--border-subtle)' }}>
              <AssetWeightEditorGrid
                assets={scopedSourceAssets}
                disabled={isExporting}
                getEffectiveWeight={getGlobalWeightFor}
                isOverridden={(a) => getGlobalWeightFor(a) !== 0}
                onAdjustAsset={(asset, step) => handleAdjustGlobalAssets([asset], step)}
                onAdjustFamily={(famAssets, step) => handleAdjustGlobalAssets(famAssets, step)}
                onResetAll={handleResetGlobalWeights}
                resetLabel="全部归零"
                emptyHint="当前范围内暂无可用眼珠素材"
              />
            </div>
          )}
        </div>

        {/* Quick Spec Shorthand Input */}
        <div>
          <div className="mb-1 text-[11px] font-medium" style={{ color: 'var(--text-secondary)' }}>
            快捷打字输入清单（逗号分隔文件，+ 拼在同一张，括号可附组权重如 4(-2)+5+6）
          </div>
          <div className="flex items-center gap-1.5">
            <input
              type="text"
              disabled={isExporting}
              value={specInput}
              onChange={(e) => setSpecInput(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === 'Enter' && specInput.trim()) handleApplySpec('replace')
              }}
              placeholder="例：13, 12, 10, 7+8, 4(-2)+5+6"
              className="min-w-0 flex-1 rounded-md px-2.5 py-1.5 text-[12px] outline-none"
              style={{
                background: 'var(--surface-muted)',
                border: '1px solid var(--border-subtle)',
                color: 'var(--text-primary)',
              }}
            />
            <button
              type="button"
              disabled={isExporting || !specInput.trim()}
              onClick={() => handleApplySpec('replace')}
              className="cursor-pointer rounded-md px-2.5 py-1.5 text-[11.5px] font-medium disabled:opacity-40"
              style={{
                background: 'var(--surface)',
                border: '1px solid var(--border-strong)',
                color: 'var(--text-primary)',
              }}
            >
              替换清单
            </button>
            <button
              type="button"
              disabled={isExporting || !specInput.trim()}
              onClick={() => handleApplySpec('append')}
              className="cursor-pointer rounded-md px-2.5 py-1.5 text-[11.5px] font-medium disabled:opacity-40"
              style={{ background: 'var(--accent-soft)', color: 'var(--accent-soft-fg)' }}
            >
              追加
            </button>
          </div>
        </div>

        {/* Editable Job List */}
        <div className="space-y-1.5">
          <div className="flex items-center justify-between">
            <span className="text-[11px] font-medium" style={{ color: 'var(--text-secondary)' }}>
              待导出清单（共 {jobs.length} 项，已启用 {enabledCount} 项 · 拼版中可直接按 −/+ 调单尺寸组占比）
            </span>
            <div className="flex items-center gap-1.5">
              <button
                type="button"
                disabled={isExporting || jobs.length >= 32}
                onClick={handleAddSingle}
                className="flex cursor-pointer items-center gap-1 rounded px-2 py-0.5 text-[11px] font-medium disabled:opacity-40"
                style={{ background: 'var(--surface-muted)', color: 'var(--text-primary)' }}
              >
                <Plus className="h-3 w-3" />
                <span>单尺寸</span>
              </button>
              <button
                type="button"
                disabled={isExporting || jobs.length >= 32}
                onClick={handleAddCombo}
                className="flex cursor-pointer items-center gap-1 rounded px-2 py-0.5 text-[11px] font-medium disabled:opacity-40"
                style={{ background: 'var(--accent-soft)', color: 'var(--accent-soft-fg)' }}
              >
                <Plus className="h-3 w-3" />
                <span>同页拼版</span>
              </button>
            </div>
          </div>

          <div className="space-y-1.5">
            {jobs.map((job) => {
              const isCombo = job.sizesMm.length > 1
              const slotWeights = getSlotWeights(job)
              const filePreview = previewNames.get(job.id) ?? ''
              const jobOverrides = job.assetWeightDeltaOverrides ?? {}
              const jobOverrideCount = Object.keys(jobOverrides).length
              const isExpanded = expandedJobWeightId === job.id

              return (
                <div
                  key={job.id}
                  className="rounded-lg px-2.5 py-2 transition-opacity"
                  style={{
                    background: 'var(--surface-muted)',
                    border: isExpanded ? '1px solid var(--accent)' : '1px solid var(--border-subtle)',
                    opacity: job.enabled ? 1 : 0.55,
                  }}
                >
                  <div className="flex flex-wrap items-center gap-2">
                    <button
                      type="button"
                      disabled={isExporting}
                      onClick={() =>
                        updateJobs((prev) =>
                          prev.map((j) => (j.id === job.id ? { ...j, enabled: !j.enabled } : j)),
                        )
                      }
                      className="cursor-pointer"
                      style={{ color: job.enabled ? 'var(--accent)' : 'var(--text-muted)' }}
                    >
                      {job.enabled ? <CheckSquare className="h-4 w-4" /> : <Square className="h-4 w-4" />}
                    </button>

                    {/* Sizes & Per-Slot Group Weight Editors */}
                    <div className="flex flex-wrap items-center gap-1">
                      {job.sizesMm.map((sz, sIdx) => {
                        const sw = slotWeights[sIdx] ?? 0
                        return (
                          <React.Fragment key={`${job.id}_${sIdx}`}>
                            {sIdx > 0 && (
                              <span className="px-0.5 text-[11px] font-semibold" style={{ color: 'var(--text-muted)' }}>
                                +
                              </span>
                            )}
                            <div
                              className="flex items-center gap-0.5 rounded px-1.5 py-0.5"
                              style={{
                                background: 'var(--surface)',
                                border:
                                  isCombo && sw !== 0
                                    ? `1px solid ${sw < 0 ? '#d97706' : 'var(--accent)'}`
                                    : '1px solid var(--border-subtle)',
                              }}
                            >
                              <input
                                type="number"
                                step="0.5"
                                min={2}
                                max={100}
                                disabled={isExporting}
                                value={sz}
                                onChange={(e) => handleSizeChange(job.id, sIdx, e.target.value)}
                                className="w-10 bg-transparent text-center font-mono text-[12px] font-semibold outline-none"
                                style={{ color: 'var(--text-primary)' }}
                              />
                              <span className="text-[10px]" style={{ color: 'var(--text-muted)' }}>
                                mm
                              </span>

                              {/* Slot group overall weight controls for multi-size combos (e.g. 4+5+6) */}
                              {isCombo && (
                                <div
                                  className="ml-1 flex items-center gap-0.5 pl-1"
                                  style={{ borderLeft: '1px solid var(--border-subtle)' }}
                                  title={`调节 ${formatSizeNum(sz)}mm 这组在整张纸中的整体占比权重（当前 ${formatWeightMultiplier(sw)}）`}
                                >
                                  <button
                                    type="button"
                                    disabled={isExporting || sw <= MIN_WEIGHT_DELTA}
                                    onClick={() => handleSlotWeightStep(job.id, sIdx, -1)}
                                    className="flex h-4 w-4 cursor-pointer items-center justify-center rounded hover:opacity-80 disabled:opacity-30"
                                    style={{ background: 'var(--surface-muted)', color: 'var(--text-primary)' }}
                                  >
                                    <Minus className="h-2.5 w-2.5" />
                                  </button>
                                  <span
                                    className="min-w-[24px] text-center font-mono text-[10px] font-semibold"
                                    style={{
                                      color:
                                        sw < 0 ? '#d97706' : sw > 0 ? 'var(--accent)' : 'var(--text-muted)',
                                    }}
                                  >
                                    {sw === 0 ? '1x' : formatWeightDelta(sw)}
                                  </span>
                                  <button
                                    type="button"
                                    disabled={isExporting || sw >= MAX_WEIGHT_DELTA}
                                    onClick={() => handleSlotWeightStep(job.id, sIdx, 1)}
                                    className="flex h-4 w-4 cursor-pointer items-center justify-center rounded hover:opacity-80 disabled:opacity-30"
                                    style={{ background: 'var(--surface-muted)', color: 'var(--text-primary)' }}
                                  >
                                    <Plus className="h-2.5 w-2.5" />
                                  </button>
                                </div>
                              )}

                              {job.sizesMm.length > 1 && (
                                <button
                                  type="button"
                                  disabled={isExporting}
                                  title="移除此尺寸"
                                  onClick={() => handleRemoveSizeFromJob(job.id, sIdx)}
                                  className="ml-0.5 cursor-pointer hover:opacity-80"
                                  style={{ color: 'var(--text-muted)' }}
                                >
                                  <X className="h-3 w-3" />
                                </button>
                              )}
                            </div>
                          </React.Fragment>
                        )
                      })}
                      {job.sizesMm.length < 4 && (
                        <button
                          type="button"
                          disabled={isExporting}
                          title="拼入另一个尺寸到同一张纸"
                          onClick={() => handleAddSizeToJob(job.id)}
                          className="cursor-pointer rounded px-1.5 py-0.5 text-[10.5px] font-medium transition-opacity hover:opacity-85"
                          style={{
                            background: 'var(--surface)',
                            color: 'var(--text-secondary)',
                            border: '1px dashed var(--border-strong)',
                          }}
                        >
                          + 拼尺寸
                        </button>
                      )}
                    </div>

                    <div className="ml-auto flex items-center gap-1.5">
                      {/* Per-job color/asset weight override toggle */}
                      <button
                        type="button"
                        disabled={isExporting}
                        title="单独微调这一张里各款颜色的权重（如让这一张里的红色少一点）"
                        onClick={() => setExpandedJobWeightId(isExpanded ? null : job.id)}
                        className="flex cursor-pointer items-center gap-1 rounded px-2 py-0.5 text-[10.5px] font-medium transition-opacity hover:opacity-90"
                        style={{
                          background: jobOverrideCount > 0 || isExpanded ? 'var(--accent-soft)' : 'var(--surface)',
                          color: jobOverrideCount > 0 || isExpanded ? 'var(--accent-soft-fg)' : 'var(--text-secondary)',
                          border:
                            jobOverrideCount > 0 || isExpanded
                              ? '1px solid var(--accent)'
                              : '1px solid var(--border-subtle)',
                        }}
                      >
                        <SlidersHorizontal className="h-3 w-3" />
                        <span>{jobOverrideCount > 0 ? `款式权重 · ${jobOverrideCount}` : '款式权重'}</span>
                      </button>

                      {isCombo && (
                        <select
                          disabled={isExporting}
                          value={job.splitDirectionOverride}
                          onChange={(e) => {
                            const nextDir = e.target.value as QuickBatchSplitOverride
                            updateJobs((prev) =>
                              prev.map((j) => (j.id === job.id ? { ...j, splitDirectionOverride: nextDir } : j)),
                            )
                          }}
                          className="rounded px-1.5 py-0.5 text-[11px] outline-none"
                          style={{
                            background: 'var(--surface)',
                            border: '1px solid var(--border-subtle)',
                            color: 'var(--text-secondary)',
                          }}
                        >
                          <option value="FOLLOW_CURRENT">{currentSplitLabel}</option>
                          <option value="TOP_BOTTOM">上下分排</option>
                          <option value="LEFT_RIGHT">左右分排</option>
                        </select>
                      )}

                      <button
                        type="button"
                        disabled={isExporting || jobs.length <= 1}
                        title="删除此条"
                        onClick={() => {
                          if (expandedJobWeightId === job.id) setExpandedJobWeightId(null)
                          updateJobs((prev) => prev.filter((j) => j.id !== job.id))
                        }}
                        className="cursor-pointer rounded p-1 transition-opacity hover:opacity-80 disabled:opacity-30"
                        style={{ color: 'var(--text-muted)' }}
                      >
                        <Trash2 className="h-3.5 w-3.5" />
                      </button>
                    </div>
                  </div>

                  <div className="mt-1 flex items-center justify-between pl-6 text-[10.5px]">
                    <span className="truncate font-mono" style={{ color: 'var(--text-muted)' }}>
                      输出文件：{filePreview}
                    </span>
                    <span style={{ color: 'var(--text-muted)' }}>
                      {isCombo
                        ? slotWeights.some((w) => w !== 0)
                          ? `组占比：${job.sizesMm.map((sz, idx) => `${formatSizeNum(sz)}(${formatWeightMultiplier(slotWeights[idx])})`).join(' : ')}`
                          : `同页 ${job.sizesMm.length} 尺寸分区分排`
                        : '单尺寸铺满整页'}
                    </span>
                  </div>

                  {/* Per-Job Asset Weight Override Drawer */}
                  {isExpanded && (
                    <div
                      className="mt-2 rounded-md p-2.5"
                      style={{
                        background: 'var(--surface)',
                        border: '1px solid var(--border-subtle)',
                      }}
                    >
                      <div className="mb-1.5 text-[10.5px]" style={{ color: 'var(--text-muted)' }}>
                        仅针对「{job.sizesMm.map((s) => `${formatSizeNum(s)}mm`).join(' + ')}」这一张的款式/颜色权重（未改动的款自动沿用通用权重）
                      </div>
                      <AssetWeightEditorGrid
                        assets={scopedSourceAssets}
                        disabled={isExporting}
                        getEffectiveWeight={(asset) =>
                          Object.prototype.hasOwnProperty.call(jobOverrides, asset.id)
                            ? clampWeight(jobOverrides[asset.id])
                            : getGlobalWeightFor(asset)
                        }
                        isOverridden={(asset) => Object.prototype.hasOwnProperty.call(jobOverrides, asset.id)}
                        onAdjustAsset={(asset, step) => handleAdjustJobAssets(job.id, [asset], step)}
                        onAdjustFamily={(famAssets, step) => handleAdjustJobAssets(job.id, famAssets, step)}
                        onResetAll={() => handleResetJobAssetWeights(job.id)}
                        resetLabel="清空本条独立权重"
                        emptyHint="当前范围内暂无可用眼珠素材"
                      />
                    </div>
                  )}
                </div>
              )
            })}
          </div>
        </div>

        {/* Progress or Completion Banner */}
        {isExporting && (
          <div
            className="rounded-lg p-3"
            style={{ background: 'var(--accent-soft)', color: 'var(--accent-soft-fg)' }}
          >
            <div className="mb-1.5 flex items-center justify-between text-[12px] font-medium">
              <span>{qb?.progressLabel || '正在批量导出...'}</span>
              <span className="font-mono">{progressPct}%</span>
            </div>
            <div className="h-1.5 w-full overflow-hidden rounded-full" style={{ background: 'rgba(128,128,128,0.22)' }}>
              <div
                className="h-full rounded-full transition-all duration-200"
                style={{ width: `${progressPct}%`, background: 'var(--accent)' }}
              />
            </div>
          </div>
        )}

        {justFinished && !isExporting && (qb?.lastExportedPaths?.length ?? 0) > 0 && (
          <div
            className="flex items-center justify-between rounded-lg px-3 py-2 text-[12px]"
            style={{
              background: 'rgba(16, 185, 129, 0.12)',
              border: '1px solid rgba(16, 185, 129, 0.32)',
              color: 'var(--text-primary)',
            }}
          >
            <div className="flex items-center gap-1.5">
              <Check className="h-4 w-4 text-emerald-500" />
              <span>已成功导出 {qb!.lastExportedPaths.length} 个文件到导出目录</span>
            </div>
            <button
              type="button"
              onClick={() => sendCmd('openExportDirectory')}
              className="cursor-pointer rounded px-2 py-0.5 text-[11px] font-semibold"
              style={{
                background: 'var(--surface)',
                border: '1px solid var(--border-strong)',
                color: 'var(--text-primary)',
              }}
            >
              打开文件夹
            </button>
          </div>
        )}
      </div>
    </ModalShell>
  )
}
