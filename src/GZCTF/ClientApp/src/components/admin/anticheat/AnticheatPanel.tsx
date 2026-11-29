import {
  ActionIcon,
  Badge,
  Box,
  Button,
  Center,
  Checkbox,
  Code,
  Collapse,
  Divider,
  Grid,
  Group,
  LoadingOverlay,
  Modal,
  MultiSelect,
  NumberInput,
  Paper,
  Progress,
  ScrollArea,
  SegmentedControl,
  Select,
  SimpleGrid,
  Skeleton,
  Stack,
  Switch,
  Table,
  Tabs,
  Text,
  Textarea,
  TextInput,
  ThemeIcon,
  Title,
  Tooltip,
  useMantineTheme,
} from '@mantine/core'
import { useDebouncedValue, useDisclosure } from '@mantine/hooks'
import { showNotification } from '@mantine/notifications'
import {
  mdiAccountMultipleOutline,
  mdiAlertDecagramOutline,
  mdiArrowLeftBold,
  mdiArrowRightBold,
  mdiCheck,
  mdiCheckCircleOutline,
  mdiChevronDown,
  mdiChevronRight,
  mdiCogOutline,
  mdiDeleteOutline,
  mdiDownloadOutline,
  mdiEyeOffOutline,
  mdiFileDocumentOutline,
  mdiHandBackLeftOutline,
  mdiMagnify,
  mdiPlus,
  mdiRefresh,
  mdiShieldAlertOutline,
  mdiShieldBugOutline,
  mdiShieldCheckOutline,
  mdiShieldLockOutline,
  mdiTimerSandComplete,
} from '@mdi/js'
import { Icon } from '@mdi/react'
import cx from 'clsx'
import dayjs from 'dayjs'
import { FC, Fragment, useEffect, useMemo, useState } from 'react'
import useSWR from 'swr'
import { WithGameEditTab } from '@Components/admin/WithGameEditTab'
import tableClasses from '@Styles/Table.module.css'

interface AcAlert {
  id: number
  gameId: number
  level: string
  rule: string
  subjectType: number
  subjectId: number
  subjectName?: string | null
  challengeId?: number
  score: number
  hitCount?: number
  title: string
  detail?: Record<string, unknown> | null
  evidences?: Record<string, unknown>[] | null
  status: number
  ackBy?: string | null
  handledBy?: string | null
  action?: string | null
  reason?: string | null
  resolution?: string | null
  raisedAt: string
  lastHitAt?: string | null
  quarantined?: boolean
}

interface AlertsResp {
  pending: number
  quarantinedCount: number
  total: number
  page: number
  pageSize: number
  items: AcAlert[]
}

interface SettingItem {
  key: string
  value: string
}

interface WhitelistItem {
  id: number
  gameId: number
  kind: string
  target: string
  note?: string | null
  createdBy?: string | null
  createdAt: string
}

interface AcMember {
  user_id: string
  user_name: string
  ip: string
  lockout_end: string
  submissions: number
  banned: boolean
}

interface AcSubmission {
  id: number
  ts: string
  user: string
  ip: string
  answer: string
  status: string
  challenge: string
  team_id: number
  team: string
}

interface AcEvent {
  kind: string
  ts: string
  challenge_id: number
  ip?: string
}

interface AcLogs {
  alert: Record<string, unknown>
  members: AcMember[]
  source_team?: string
  source_team_id?: number
  source_members?: AcMember[]
  submissions: AcSubmission[]
  events: AcEvent[]
}

const ITEM_COUNT_PER_PAGE = 20

const RULE_SHORT: Record<string, string> = {
  D01: '盗用他队动态 flag',
  D01b: '跨题复用 flag',
  D01c: '零交互直提静态题',
  D01c_fast: '静态题极速秒杀',
  D04: '高频错答爆破',
  D05: '蜜罐端口扫描',
}

const RULE_NAMES: Record<string, string> = {
  D01: 'D01 提交他队动态 flag',
  D01b: 'D01b 跨题复用 flag',
  D01c: 'D01c 静态题零交互直提',
  D01c_fast: 'D01c_fast 静态题极速秒杀',
  D04: 'D04 高频错答爆破',
  D05: 'D05 疑似 AI/工具扫端口',
}

const RULE_ORDER = ['D01', 'D01b', 'D01c', 'D01c_fast', 'D04', 'D05']

const ACTION_DESC: Record<string, string> = {
  ignore: '记录归档并自动解除风控隔离',
  warn: '向涉事队伍推送站内小弹窗警告并解除隔离，成绩不动',
  quarantine: '立即切入风控隔离态，前端展示“请等待工作人员处理”并销毁容器',
  release: '解除队伍风控隔离，恢复正常比赛（告警仍保留待定性）',
  suspend: '移出排行榜并转为正式停赛，可撤销',
  lock_team: '禁止启动容器与继续提交',
  mark_cheat: '把该次提交标记为作弊',
  lock_user: '封禁勾选的涉案账号，其他成员不受影响',
  restore: '按处置记录回滚上一次动作并解除隔离',
}

const ACTION_NAMES: Record<string, string> = {
  ignore: '忽略并放行',
  warn: '发送警告弹窗',
  quarantine: '切入风控隔离',
  release: '解除风控隔离',
  suspend: '停赛',
  lock_team: '锁定队伍',
  mark_cheat: '标记作弊',
  lock_user: '封禁账号',
  restore: '撤销处置',
}

const ACTION_SHORT: Record<string, string> = {
  ignore: '已忽略',
  warn: '已警告',
  quarantine: '已隔离',
  release: '已放行',
  suspend: '已停赛',
  lock_team: '已锁队',
  mark_cheat: '已标记作弊',
  lock_user: '已封号',
  restore: '已撤销',
}

const RESULT_NAMES: Record<string, string> = {
  Accepted: '通过',
  WrongAnswer: '错误',
  FlagSubmitted: '提交中',
  CheatDetected: '判定作弊',
  NotFound: '未找到',
}

const KIND_NAMES: Record<string, string> = {
  challenge_view: '查看题目',
  attachment_download: '下载附件',
  container_start: '启动容器',
}

const LEVEL_LABELS: Record<string, string> = { red: '严重', yellow: '可疑', blue: '关注' }
const levelColor = (level: string) => (level === 'red' ? 'red' : level === 'yellow' ? 'yellow' : 'blue')

const text = (row: AcAlert, key: string) => {
  const v = (row.detail ?? {})[key]
  return v === null || v === undefined ? '' : String(v)
}

const reqJson = async (method: string, url: string, body?: unknown) => {
  const resp = await fetch(url, {
    method,
    credentials: 'same-origin',
    headers: { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body),
  })
  const data = await resp.json().catch(() => ({}))
  return { ok: resp.ok, status: resp.status, data }
}

export const AnticheatPanel: FC<{ gameId: number; mode?: 'alerts' | 'settings' }> = ({
  gameId,
  mode = 'alerts',
}) => {
  const theme = useMantineTheme()

  const [tab, setTab] = useState<string | null>(mode === 'settings' ? 'settings' : 'alerts')
  const [level, setLevel] = useState<string>('all')
  const [state, setState] = useState<string>('all')
  const [rulesFilter, setRulesFilter] = useState<string[]>([])
  const [searchText, setSearchText] = useState('')
  const [debouncedQ] = useDebouncedValue(searchText, 300)
  const [sort, setSort] = useState<string>('time')
  const [page, setPage] = useState(1)

  const [selectedIds, setSelectedIds] = useState<number[]>([])
  const [expanded, setExpanded] = useState<number | null>(null)
  const [logs, setLogs] = useState<Record<number, AcLogs>>({})
  const [selectedUsersByAlert, setSelectedUsersByAlert] = useState<Record<number, string[]>>({})

  // 单条 / 批量处置 Modal 状态
  const [picked, setPicked] = useState<AcAlert | null>(null)
  const [batchMode, setBatchMode] = useState(false)
  const [action, setAction] = useState<string>('suspend')
  const [targetUsers, setTargetUsers] = useState<string[]>([])
  const [includeSourceTeam, setIncludeSourceTeam] = useState(false)
  const [broadcastNotice, setBroadcastNotice] = useState(false)
  const [reason, setReason] = useState('')
  const [opened, { open, close }] = useDisclosure(false)
  const [busy, setBusy] = useState(false)

  // 白名单表单
  const [wlKind, setWlKind] = useState<string>('ip_cidr')
  const [wlTarget, setWlTarget] = useState('')
  const [wlNote, setWlNote] = useState('')
  const [wlGlobal, setWlGlobal] = useState(false)

  const alertsUrl = useMemo(() => {
    if (gameId <= 0) return null
    const params = new URLSearchParams()
    params.set('gameId', String(gameId))
    params.set('page', String(page))
    params.set('pageSize', String(ITEM_COUNT_PER_PAGE))
    params.set('sort', sort)
    if (level !== 'all') params.set('level', level)
    if (state === 'pending') params.set('status', '0')
    else if (state === 'done') params.set('status', '2')
    else if (state === 'quarantined') params.set('quarantined', 'true')
    if (rulesFilter.length > 0) params.set('rules', rulesFilter.join(','))
    if (debouncedQ.trim()) params.set('q', debouncedQ.trim())
    return `/api/admin/anticheat/alerts?${params.toString()}`
  }, [gameId, page, sort, level, state, rulesFilter, debouncedQ])

  const { data, mutate, isLoading } = useSWR<AlertsResp>(alertsUrl, { refreshInterval: 15000 })
  const { data: stats } = useSWR<any>(gameId > 0 ? `/api/admin/anticheat/stats?gameId=${gameId}` : null, {
    refreshInterval: 60000,
  })
  const { data: settings, mutate: mutateSettings } = useSWR<SettingItem[]>(
    gameId > 0 ? '/api/admin/anticheat/settings' : null
  )
  const { data: whitelist, mutate: mutateWhitelist } = useSWR<WhitelistItem[]>(
    gameId > 0 ? `/api/admin/anticheat/whitelist?gameId=${gameId}` : null
  )

  const rows = data?.items ?? []
  const pending = data?.pending ?? 0
  const quarantinedCount = data?.quarantinedCount ?? 0
  const total = data?.total ?? 0
  const maxPage = Math.max(1, Math.ceil(total / ITEM_COUNT_PER_PAGE))

  useEffect(() => {
    setPage(1)
    setSelectedIds([])
  }, [level, state, rulesFilter, debouncedQ, sort])

  useEffect(() => {
    const onRaised = (e: Event) => {
      const detail = (e as CustomEvent<{ gameId?: number }>).detail
      if (!detail?.gameId || detail.gameId === gameId) mutate()
    }
    window.addEventListener('ac:alert-raised', onRaised)
    return () => window.removeEventListener('ac:alert-raised', onRaised)
  }, [gameId, mutate])

  const notifyAlertsChanged = () => {
    window.dispatchEvent(new CustomEvent('ac:alerts-changed'))
  }

  const ruleCounts = useMemo(() => {
    const map: Record<string, number> = {}
    ;(stats?.byRule ?? []).forEach((r: any) => {
      map[r.rule] = (map[r.rule] ?? 0) + (r.count ?? 0)
    })
    return map
  }, [stats])

  const maxRuleCount = Math.max(1, ...Object.values(ruleCounts))

  const allOnPageSelected = rows.length > 0 && rows.every((r) => selectedIds.includes(r.id))
  const toggleSelectAll = () => {
    if (allOnPageSelected) {
      setSelectedIds((prev) => prev.filter((id) => !rows.some((r) => r.id === id)))
    } else {
      setSelectedIds((prev) => Array.from(new Set([...prev, ...rows.map((r) => r.id)])))
    }
  }
  const toggleSelect = (id: number) => {
    setSelectedIds((prev) => (prev.includes(id) ? prev.filter((x) => x !== id) : [...prev, id]))
  }

  const loadLogs = async (row: AcAlert) => {
    if (expanded === row.id) {
      setExpanded(null)
      return
    }
    setExpanded(row.id)
    if (logs[row.id]) return
    try {
      const resp = await fetch(`/api/admin/anticheat/alerts/${row.id}/logs`, { credentials: 'same-origin' })
      if (!resp.ok) throw new Error(`HTTP ${resp.status}`)
      const d = (await resp.json()) as AcLogs
      setLogs((prev) => ({ ...prev, [row.id]: d }))
    } catch (e) {
      showNotification({ color: 'red', title: '读取涉案日志失败', message: String(e) })
    }
  }

  const doAck = async (row: AcAlert) => {
    const r = await reqJson('POST', `/api/admin/anticheat/alerts/${row.id}/ack`)
    if (!r.ok) {
      showNotification({ color: 'orange', title: '认领失败', message: (r.data as any)?.message ?? `HTTP ${r.status}` })
      return
    }
    showNotification({ color: 'teal', title: '已认领案件', message: `#AC-${row.id} 已由 ${(r.data as any)?.ackBy} 接管` })
    notifyAlertsChanged()
    await mutate()
  }

  const quickAction = async (row: AcAlert, act: 'release' | 'ignore') => {
    setBusy(true)
    try {
      const r = await reqJson('POST', `/api/admin/anticheat/alerts/${row.id}/handle`, {
        action: act,
        reason: act === 'release' ? '快捷放行隔离' : '快捷忽略归档',
      })
      if (!r.ok) {
        showNotification({ color: 'red', title: '操作失败', message: (r.data as any)?.message ?? `HTTP ${r.status}` })
        return
      }
      showNotification({
        color: 'teal',
        title: act === 'release' ? '已放行隔离' : '已忽略归档',
        message: (r.data as any)?.resolution ?? '操作已生效',
        autoClose: 5000,
      })
      setLogs((prev) => {
        const next = { ...prev }
        delete next[row.id]
        return next
      })
      notifyAlertsChanged()
      await mutate()
    } finally {
      setBusy(false)
    }
  }

  const openHandle = (row: AcAlert, presetAction?: string, presetUsers?: string[]) => {
    setBatchMode(false)
    setPicked(row)
    setAction(presetAction ?? (row.rule === 'D04' ? 'warn' : 'suspend'))
    setTargetUsers(presetUsers ?? [])
    setIncludeSourceTeam(false)
    setBroadcastNotice(false)
    setReason('')
    open()
  }

  const openBatchHandle = (presetAction: string) => {
    if (selectedIds.length === 0) return
    setBatchMode(true)
    setPicked(null)
    setAction(presetAction)
    setTargetUsers([])
    setIncludeSourceTeam(false)
    setBroadcastNotice(false)
    setReason('')
    open()
  }

  const submitHandle = async () => {
    setBusy(true)
    try {
      if (batchMode) {
        const r = await reqJson('POST', '/api/admin/anticheat/alerts/batch-handle', {
          alertIds: selectedIds,
          action,
          reason,
          includeSourceTeam,
          broadcastNotice,
        })
        if (!r.ok) {
          showNotification({ color: 'red', title: '批量处置失败', message: (r.data as any)?.message ?? `HTTP ${r.status}` })
          return
        }
        const d = r.data as any
        showNotification({
          color: d.failed > 0 ? 'orange' : 'teal',
          title: '批量处置完成',
          message: `成功 ${d.succeeded ?? 0} 条，失败 ${d.failed ?? 0} 条`,
          autoClose: 6000,
        })
        setSelectedIds([])
        close()
        notifyAlertsChanged()
        await mutate()
        return
      }

      if (!picked) return
      const r = await reqJson('POST', `/api/admin/anticheat/alerts/${picked.id}/handle`, {
        action,
        reason,
        userIds: action === 'lock_user' ? targetUsers : null,
        includeSourceTeam,
        broadcastNotice,
      })
      if (!r.ok) {
        showNotification({ color: 'red', title: '处置失败', message: (r.data as any)?.message ?? `HTTP ${r.status}` })
        return
      }
      showNotification({
        color: action === 'release' || action === 'ignore' ? 'teal' : 'red',
        title: '反作弊处置生效',
        message: `[${RULE_NAMES[picked.rule] ?? picked.rule}] ${text(picked, 'team') || picked.subjectName} — ${
          (r.data as any)?.resolution ?? '已处置'
        }`,
        autoClose: 8000,
        withCloseButton: true,
      })
      close()
      setLogs((prev) => {
        const next = { ...prev }
        delete next[picked.id]
        return next
      })
      notifyAlertsChanged()
      await mutate()
    } finally {
      setBusy(false)
    }
  }

  const doRestore = async (row: AcAlert) => {
    setBusy(true)
    try {
      const r = await reqJson('POST', `/api/admin/anticheat/alerts/${row.id}/handle`, {
        action: 'restore',
        reason: '管理员在已处置列表中撤销',
      })
      if (!r.ok) {
        showNotification({ color: 'red', title: '撤销失败', message: (r.data as any)?.message ?? `HTTP ${r.status}` })
        return
      }
      showNotification({
        color: 'teal',
        title: '已撤销',
        message: (r.data as any)?.resolution ?? '处置已回滚',
        autoClose: 6000,
      })
      setLogs((prev) => {
        const next = { ...prev }
        delete next[row.id]
        return next
      })
      notifyAlertsChanged()
      await mutate()
    } finally {
      setBusy(false)
    }
  }

  const saveSettings = async (key: string, value: string) => {
    const r = await reqJson('PUT', '/api/admin/anticheat/settings', [{ key, value }])
    if (!r.ok) {
      showNotification({ color: 'red', title: '保存失败', message: (r.data as any)?.message ?? `HTTP ${r.status}` })
      return
    }
    showNotification({ color: 'teal', title: '已保存', message: `${key} 已更新，5 秒内生效` })
    await mutateSettings()
  }

  const addWhitelist = async () => {
    if (!wlTarget.trim()) return
    const r = await reqJson('POST', '/api/admin/anticheat/whitelist', {
      gameId: wlGlobal ? 0 : gameId,
      kind: wlKind,
      target: wlTarget.trim(),
      note: wlNote.trim(),
    })
    if (!r.ok) {
      showNotification({ color: 'red', title: '添加白名单失败', message: (r.data as any)?.message ?? `HTTP ${r.status}` })
      return
    }
    setWlTarget('')
    setWlNote('')
    showNotification({ color: 'teal', title: '已加入白名单', message: `${wlKind}: ${wlTarget.trim()}` })
    await mutateWhitelist()
  }

  const removeWhitelist = async (id: number) => {
    const r = await reqJson('DELETE', `/api/admin/anticheat/whitelist/${id}`)
    if (!r.ok) {
      showNotification({ color: 'red', title: '删除失败', message: `HTTP ${r.status}` })
      return
    }
    await mutateWhitelist()
  }

  const hasSourceTeam = Boolean(picked && (Number(picked.detail?.source_team_id ?? 0) > 0 || text(picked, 'source_team')))

  const content = (
    <>
      <Stack gap="md" w="100%">
        {mode !== 'settings' && (
          <SimpleGrid cols={{ base: 2, sm: 4 }} spacing="sm">
            <StatCard
              icon={mdiShieldAlertOutline}
              label="待处理"
              value={pending}
              hint={pending > 0 ? '需要人工判断' : '队列已清空'}
              color={pending > 0 ? 'red' : 'teal'}
              active={state === 'pending'}
              onClick={() => {
                setState(state === 'pending' ? 'all' : 'pending')
                setTab('alerts')
              }}
            />
            <StatCard
              icon={mdiShieldLockOutline}
              label="风控隔离中"
              value={quarantinedCount}
              hint="前端等待核查队列"
              color={quarantinedCount > 0 ? 'orange' : 'teal'}
              active={state === 'quarantined'}
              onClick={() => {
                setState(state === 'quarantined' ? 'all' : 'quarantined')
                setTab('alerts')
              }}
            />
            <StatCard
              icon={mdiTimerSandComplete}
              label="本场提交"
              value={stats?.submissions ?? '—'}
              hint="判题总量"
              color={theme.primaryColor}
              onClick={() => setTab('stats')}
            />
            <StatCard
              icon={mdiCheckCircleOutline}
              label="当前匹配"
              value={total}
              hint="符合筛选条件的告警"
              color="indigo"
              onClick={() => {
                setLevel('all')
                setState('all')
                setRulesFilter([])
                setSearchText('')
                setTab('alerts')
              }}
            />
          </SimpleGrid>
        )}

        <Tabs value={tab} onChange={setTab} w="100%">
          <Tabs.List mb="md">
            {mode !== 'settings' && (
              <>
                <Tabs.Tab value="alerts" leftSection={<Icon path={mdiShieldAlertOutline} size={1} />}>
                  告警队列
                </Tabs.Tab>
                <Tabs.Tab value="stats" leftSection={<Icon path={mdiAlertDecagramOutline} size={1} />}>
                  规则分布
                </Tabs.Tab>
              </>
            )}
            <Tabs.Tab value="whitelist" leftSection={<Icon path={mdiShieldCheckOutline} size={1} />}>
              白名单
            </Tabs.Tab>
            {mode !== 'alerts' && (
              <Tabs.Tab value="settings" leftSection={<Icon path={mdiCogOutline} size={1} />}>
                配置
              </Tabs.Tab>
            )}
          </Tabs.List>

          <Tabs.Panel value="alerts">
            <Stack gap="xs" mb="sm">
              <Group justify="space-between" wrap="wrap" gap="xs">
                <Group gap="xs" wrap="wrap">
                  <SegmentedControl
                    size="xs"
                    color={theme.primaryColor}
                    bg="transparent"
                    value={level}
                    onChange={setLevel}
                    data={[
                      { value: 'all', label: '全部级别' },
                      { value: 'red', label: '严重' },
                      { value: 'yellow', label: '可疑' },
                      { value: 'blue', label: '关注' },
                    ]}
                  />
                  <SegmentedControl
                    size="xs"
                    color={theme.primaryColor}
                    bg="transparent"
                    value={state}
                    onChange={setState}
                    data={[
                      { value: 'all', label: '不限' },
                      { value: 'pending', label: '待处理' },
                      { value: 'quarantined', label: '隔离中' },
                      { value: 'done', label: '已处置' },
                    ]}
                  />
                  <MultiSelect
                    size="xs"
                    w="15rem"
                    placeholder="按规则筛选..."
                    value={rulesFilter}
                    onChange={setRulesFilter}
                    data={RULE_ORDER.map((r) => ({ value: r, label: RULE_SHORT[r] ?? r }))}
                    clearable
                  />
                  <TextInput
                    size="xs"
                    w="14rem"
                    placeholder="搜索队伍 / 账号 / IP / Flag"
                    leftSection={<Icon path={mdiMagnify} size={0.75} />}
                    value={searchText}
                    onChange={(e) => setSearchText(e.currentTarget.value)}
                  />
                  <Select
                    size="xs"
                    w="8rem"
                    value={sort}
                    onChange={(v) => setSort(v ?? 'time')}
                    data={[
                      { value: 'time', label: '按最新时间' },
                      { value: 'score', label: '按风险分' },
                      { value: 'hits', label: '按命中次数' },
                    ]}
                  />
                </Group>

                <Group gap={6} wrap="nowrap">
                  <Tooltip label="刷新">
                    <ActionIcon
                      variant="light"
                      size="md"
                      onClick={() => {
                        mutate()
                        mutateSettings()
                      }}
                    >
                      <Icon path={mdiRefresh} size={0.9} />
                    </ActionIcon>
                  </Tooltip>
                  <ActionIcon variant="default" size="md" disabled={page <= 1} onClick={() => setPage(page - 1)}>
                    <Icon path={mdiArrowLeftBold} size={0.8} />
                  </ActionIcon>
                  <Text fw={700} size="xs" w="3.5rem" ta="center">
                    {page} / {maxPage}
                  </Text>
                  <ActionIcon variant="default" size="md" disabled={page >= maxPage} onClick={() => setPage(page + 1)}>
                    <Icon path={mdiArrowRightBold} size={0.8} />
                  </ActionIcon>
                </Group>
              </Group>

              {selectedIds.length > 0 && (
                <Paper withBorder p="xs" radius="md" bg="var(--mantine-color-red-light)">
                  <Group justify="space-between" wrap="wrap" gap="xs">
                    <Text size="xs" fw={700}>
                      已选中 {selectedIds.length} 条告警
                    </Text>
                    <Group gap={6} wrap="wrap">
                      <Button size="compact-xs" variant="light" color="teal" onClick={() => openBatchHandle('release')}>
                        批量放行隔离
                      </Button>
                      <Button size="compact-xs" variant="light" color="gray" onClick={() => openBatchHandle('ignore')}>
                        批量忽略
                      </Button>
                      <Button size="compact-xs" variant="light" color="orange" onClick={() => openBatchHandle('warn')}>
                        批量警告弹窗
                      </Button>
                      <Button size="compact-xs" variant="light" color="red" onClick={() => openBatchHandle('quarantine')}>
                        批量隔离
                      </Button>
                      <Button size="compact-xs" variant="filled" color="red" onClick={() => openBatchHandle('suspend')}>
                        批量停赛
                      </Button>
                      <Button size="compact-xs" variant="subtle" color="gray" onClick={() => setSelectedIds([])}>
                        清空勾选
                      </Button>
                    </Group>
                  </Group>
                </Paper>
              )}
            </Stack>

            <Paper shadow="md" radius="md" pos="relative" style={{ overflow: 'hidden' }}>
              <Box
                px="md"
                py={8}
                style={{
                  borderBottom: `1px solid var(--mantine-color-default-border)`,
                  background: `linear-gradient(90deg, var(--mantine-color-${pending > 0 ? 'red' : 'teal'}-light), transparent 70%)`,
                }}
              >
                <Group justify="space-between" gap="xs" wrap="nowrap">
                  <Group gap={6} wrap="nowrap">
                    <Icon path={mdiShieldAlertOutline} size={0.8} color={pending > 0 ? theme.colors.red[6] : undefined} />
                    <Text size="xs" fw={700}>
                      {pending > 0 ? `${pending} 条告警等待处置` : '当前没有待处理告警'}
                      {quarantinedCount > 0 ? ` · ${quarantinedCount} 支队伍处于风控隔离中` : ''}
                    </Text>
                  </Group>
                  <Text size="xs" c="dimmed">
                    共 {total} 条 · 每页 {ITEM_COUNT_PER_PAGE}
                  </Text>
                </Group>
              </Box>

              <LoadingOverlay visible={isLoading} overlayProps={{ blur: 1 }} />

              {isLoading && rows.length === 0 ? (
                <Stack p="md" gap={6}>
                  {Array.from({ length: 6 }).map((_, i) => (
                    <Skeleton key={i} height={34} radius="sm" />
                  ))}
                </Stack>
              ) : rows.length === 0 ? (
                <Center mih="calc(100vh - 440px)">
                  <Stack align="center" gap={6}>
                    <ThemeIcon size={56} radius="xl" variant="light" color="teal">
                      <Icon path={mdiEyeOffOutline} size={1.8} />
                    </ThemeIcon>
                    <Text fw={600}>没有符合条件的告警</Text>
                    <Text size="xs" c="dimmed">
                      换一个筛选条件，或等待新的判题/监控事件
                    </Text>
                  </Stack>
                </Center>
              ) : (
                <ScrollArea h="calc(100vh - 440px)" offsetScrollbars scrollbarSize={4}>
                  <Table className={cx(tableClasses.table, tableClasses.fixed)} highlightOnHover verticalSpacing={6}>
                    <Table.Thead>
                      <Table.Tr>
                        <Table.Th w="2.2rem">
                          <Checkbox size="xs" checked={allOnPageSelected} onChange={toggleSelectAll} />
                        </Table.Th>
                        <Table.Th w="2rem" />
                        <Table.Th w="7.2rem">最新时间</Table.Th>
                        <Table.Th w="6.5rem">原始队伍</Table.Th>
                        <Table.Th w="7rem">涉事队伍</Table.Th>
                        <Table.Th w="6rem">题目</Table.Th>
                        <Table.Th w="100%">摘要 / 证据</Table.Th>
                        <Table.Th w="8.5rem">触发规则</Table.Th>
                        <Table.Th w="5.5rem">状态</Table.Th>
                        <Table.Th w="9.5rem">操作</Table.Th>
                      </Table.Tr>
                    </Table.Thead>
                    <Table.Tbody>
                      {rows.map((row) => {
                        const isOpen = expanded === row.id
                        const detail = logs[row.id]
                        const shadow = theme.colors[levelColor(row.level)]?.[6]
                        const checked = selectedIds.includes(row.id)
                        const checkedMembers = selectedUsersByAlert[row.id] ?? []

                        return (
                          <Fragment key={row.id}>
                            <Table.Tr
                              style={{
                                cursor: 'pointer',
                                borderLeft: `3px solid ${row.status === 0 ? shadow : 'transparent'}`,
                                opacity: row.status === 0 ? 1 : 0.72,
                              }}
                              onClick={() => loadLogs(row)}
                            >
                              <Table.Td onClick={(e) => e.stopPropagation()}>
                                <Checkbox size="xs" checked={checked} onChange={() => toggleSelect(row.id)} />
                              </Table.Td>
                              <Table.Td>
                                <ActionIcon variant="subtle" size="sm" color="gray">
                                  <Icon path={isOpen ? mdiChevronDown : mdiChevronRight} size={0.9} />
                                </ActionIcon>
                              </Table.Td>
                              <Table.Td>
                                <Badge size="sm" variant="light" color="indigo" fullWidth>
                                  {dayjs(row.lastHitAt ?? row.raisedAt).format('MM/DD HH:mm:ss')}
                                </Badge>
                              </Table.Td>
                              <Table.Td>
                                <Text ff="monospace" size="sm" fw={600} className={tableClasses.overflow}>
                                  {text(row, 'source_team') || '—'}
                                </Text>
                              </Table.Td>
                              <Table.Td>
                                <Group gap={4} wrap="nowrap">
                                  <Text ff="monospace" size="sm" fw={700} className={tableClasses.overflow}>
                                    {text(row, 'team') || row.subjectName || row.subjectId}
                                  </Text>
                                  {row.quarantined && (
                                    <Tooltip label="该队伍当前处于风控隔离态，前端显示等待处理页">
                                      <Badge size="xs" color="orange" variant="filled">
                                        隔离
                                      </Badge>
                                    </Tooltip>
                                  )}
                                </Group>
                              </Table.Td>
                              <Table.Td>
                                <Text size="sm" className={tableClasses.overflow}>
                                  {text(row, 'challenge') || '—'}
                                </Text>
                              </Table.Td>
                              <Table.Td>
                                <Tooltip label={row.title} multiline w={360} withArrow>
                                  <Text size="xs" c="dimmed" className={tableClasses.overflow}>
                                    {text(row, 'answer') || row.title}
                                  </Text>
                                </Tooltip>
                              </Table.Td>
                              <Table.Td>
                                <Group gap={4} wrap="nowrap">
                                  <Badge size="sm" color={levelColor(row.level)} variant="light" radius="sm">
                                    {RULE_SHORT[row.rule] ?? row.rule}
                                  </Badge>
                                  {(row.hitCount ?? 1) > 1 && (
                                    <Badge size="xs" color="red" variant="outline">
                                      ×{row.hitCount}
                                    </Badge>
                                  )}
                                </Group>
                              </Table.Td>
                              <Table.Td>
                                {row.status === 0 ? (
                                  <Tooltip label={row.ackBy ? `已由 ${row.ackBy} 认领` : '尚未认领'}>
                                    <Badge size="sm" color={row.ackBy ? 'orange' : 'red'} variant="filled">
                                      {row.ackBy ? `处理中` : '待处理'}
                                    </Badge>
                                  </Tooltip>
                                ) : (
                                  <Badge size="sm" color="gray" variant="light">
                                    {ACTION_SHORT[row.action ?? ''] ?? '已处置'}
                                  </Badge>
                                )}
                              </Table.Td>
                              <Table.Td onClick={(e) => e.stopPropagation()}>
                                <Group gap={4} wrap="nowrap">
                                  {row.status === 0 ? (
                                    <>
                                      {!row.ackBy && (
                                        <Tooltip label="认领案件（防多人重复处理）">
                                          <ActionIcon size="sm" variant="subtle" color="orange" onClick={() => doAck(row)}>
                                            <Icon path={mdiHandBackLeftOutline} size={0.8} />
                                          </ActionIcon>
                                        </Tooltip>
                                      )}
                                      {row.quarantined ? (
                                        <Tooltip label="一键解除风控隔离，恢复队伍比赛操作">
                                          <Button
                                            size="compact-xs"
                                            color="teal"
                                            variant="light"
                                            loading={busy}
                                            onClick={() => quickAction(row, 'release')}
                                          >
                                            放行
                                          </Button>
                                        </Tooltip>
                                      ) : (
                                        <Tooltip label="一键忽略并归档该告警">
                                          <Button
                                            size="compact-xs"
                                            color="gray"
                                            variant="subtle"
                                            loading={busy}
                                            onClick={() => quickAction(row, 'ignore')}
                                          >
                                            忽略
                                          </Button>
                                        </Tooltip>
                                      )}
                                      <Button
                                        size="compact-xs"
                                        color={levelColor(row.level)}
                                        variant="light"
                                        onClick={() => openHandle(row)}
                                      >
                                        处置
                                      </Button>
                                    </>
                                  ) : (
                                    <Button
                                      size="compact-xs"
                                      color="gray"
                                      variant="subtle"
                                      loading={busy}
                                      onClick={() => doRestore(row)}
                                    >
                                      撤销
                                    </Button>
                                  )}
                                </Group>
                              </Table.Td>
                            </Table.Tr>

                            <Table.Tr>
                              <Table.Td colSpan={10} p={0} style={{ border: isOpen ? undefined : 'none' }}>
                                <Collapse expanded={isOpen}>
                                  <Box
                                    p="md"
                                    style={{ background: 'var(--mantine-color-default-hover)', borderLeft: `3px solid ${shadow}` }}
                                  >
                                    <Stack gap="md">
                                      <Group justify="space-between" wrap="wrap" gap="xs">
                                        <Group gap="xs" wrap="wrap">
                                          <Badge color={levelColor(row.level)} variant="filled">
                                            风险 {row.score}
                                          </Badge>
                                          <Badge color="gray" variant="light">
                                            {RULE_NAMES[row.rule] ?? row.rule}
                                          </Badge>
                                          {row.ackBy && (
                                            <Badge color="orange" variant="light">
                                              认领人：{row.ackBy}
                                            </Badge>
                                          )}
                                          <Text size="sm" fw={600}>
                                            {row.title}
                                          </Text>
                                        </Group>
                                        <Group gap={6}>
                                          {checkedMembers.length > 0 && (
                                            <Button
                                              size="compact-xs"
                                              color="red"
                                              variant="filled"
                                              onClick={() => openHandle(row, 'lock_user', checkedMembers)}
                                            >
                                              批量封禁已选 {checkedMembers.length} 个账号
                                            </Button>
                                          )}
                                          <Button
                                            size="compact-xs"
                                            variant="default"
                                            leftSection={<Icon path={mdiDownloadOutline} size={0.7} />}
                                            component="a"
                                            href={`/api/admin/anticheat/alerts/${row.id}/export?format=md`}
                                            target="_blank"
                                          >
                                            导出证据 (MD)
                                          </Button>
                                        </Group>
                                      </Group>

                                      {detail ? (
                                        <>
                                          <Grid align="flex-start">
                                            <Grid.Col span={{ base: 12, lg: 7 }}>
                                              <SectionTitle
                                                icon={mdiAccountMultipleOutline}
                                                text={`涉案账号 ${detail.members.length + (detail.source_members?.length ?? 0)}（可多选批量封禁）`}
                                              />
                                              <Stack gap={8}>
                                                <MemberGroupHeader
                                                  color="orange"
                                                  label="涉事队伍"
                                                  team={text(row, 'team') || row.subjectName || '未知队伍'}
                                                  count={detail.members.length}
                                                />
                                                {detail.members.map((m) => (
                                                  <MemberRow
                                                    key={m.user_id}
                                                    row={row}
                                                    member={m}
                                                    checked={checkedMembers.includes(m.user_id)}
                                                    onToggle={() =>
                                                      setSelectedUsersByAlert((prev) => {
                                                        const cur = prev[row.id] ?? []
                                                        return {
                                                          ...prev,
                                                          [row.id]: cur.includes(m.user_id)
                                                            ? cur.filter((x) => x !== m.user_id)
                                                            : [...cur, m.user_id],
                                                        }
                                                      })
                                                    }
                                                    submitter={text(row, 'user')}
                                                    onHandle={openHandle}
                                                  />
                                                ))}
                                                {(detail.source_members?.length ?? 0) > 0 && (
                                                  <>
                                                    <MemberGroupHeader
                                                      color="blue"
                                                      label="源队伍 / 泄漏方"
                                                      team={detail.source_team || `#${detail.source_team_id ?? 0}`}
                                                      count={detail.source_members!.length}
                                                    />
                                                    {detail.source_members!.map((m) => (
                                                      <MemberRow
                                                        key={`v-${m.user_id}`}
                                                        row={row}
                                                        member={m}
                                                        victim
                                                        checked={checkedMembers.includes(m.user_id)}
                                                        onToggle={() =>
                                                          setSelectedUsersByAlert((prev) => {
                                                            const cur = prev[row.id] ?? []
                                                            return {
                                                              ...prev,
                                                              [row.id]: cur.includes(m.user_id)
                                                                ? cur.filter((x) => x !== m.user_id)
                                                                : [...cur, m.user_id],
                                                            }
                                                          })
                                                        }
                                                        submitter={text(row, 'user')}
                                                        onHandle={openHandle}
                                                      />
                                                    ))}
                                                  </>
                                                )}
                                              </Stack>
                                            </Grid.Col>

                                            <Grid.Col span={{ base: 12, lg: 5 }}>
                                              <SectionTitle
                                                icon={mdiFileDocumentOutline}
                                                text={`该题提交记录 ${detail.submissions.length}`}
                                              />
                                              <ScrollArea h={Math.min(48 + detail.submissions.length * 34, 240)} offsetScrollbars>
                                                <Table fz="xs" highlightOnHover>
                                                  <Table.Thead>
                                                    <Table.Tr>
                                                      <Table.Th>时间</Table.Th>
                                                      <Table.Th>队伍 / IP</Table.Th>
                                                      <Table.Th>内容</Table.Th>
                                                      <Table.Th>判定</Table.Th>
                                                    </Table.Tr>
                                                  </Table.Thead>
                                                  <Table.Tbody>
                                                    {detail.submissions.map((s) => (
                                                      <Table.Tr key={s.id}>
                                                        <Table.Td>
                                                          <Text size="xs" c="dimmed">
                                                            {dayjs(s.ts).format('MM/DD HH:mm:ss')}
                                                          </Text>
                                                        </Table.Td>
                                                        <Table.Td>
                                                          <Stack gap={0}>
                                                            <Text size="xs" fw={600}>
                                                              {s.team || `#${s.team_id}`} · {s.user}
                                                            </Text>
                                                            <Text size="xs" c="dimmed" ff="monospace">
                                                              {s.ip || '未知 IP'}
                                                            </Text>
                                                          </Stack>
                                                        </Table.Td>
                                                        <Table.Td>
                                                          <Code
                                                            style={{
                                                              maxWidth: 140,
                                                              display: 'inline-block',
                                                              overflow: 'hidden',
                                                              textOverflow: 'ellipsis',
                                                              whiteSpace: 'nowrap',
                                                            }}
                                                          >
                                                            {s.answer}
                                                          </Code>
                                                        </Table.Td>
                                                        <Table.Td>
                                                          <Badge
                                                            size="xs"
                                                            color={
                                                              s.status === 'Accepted'
                                                                ? 'teal'
                                                                : s.status === 'CheatDetected'
                                                                  ? 'red'
                                                                  : 'gray'
                                                            }
                                                            variant="light"
                                                          >
                                                            {RESULT_NAMES[s.status] ?? s.status}
                                                          </Badge>
                                                        </Table.Td>
                                                      </Table.Tr>
                                                    ))}
                                                  </Table.Tbody>
                                                </Table>
                                              </ScrollArea>
                                            </Grid.Col>
                                          </Grid>

                                          {Array.isArray(detail.alert?.evidences) &&
                                            (detail.alert.evidences as Record<string, unknown>[]).length > 1 && (
                                              <div>
                                                <SectionTitle
                                                  icon={mdiShieldAlertOutline}
                                                  text={`历史多次命中证据链（共 ${(detail.alert.evidences as Record<string, unknown>[]).length} 条）`}
                                                />
                                                <ScrollArea mah={180} offsetScrollbars>
                                                  <Table fz="xs" highlightOnHover>
                                                    <Table.Thead>
                                                      <Table.Tr>
                                                        <Table.Th w="7.5rem">命中时间</Table.Th>
                                                        <Table.Th w="9rem">账号 / IP</Table.Th>
                                                        <Table.Th>证据详情</Table.Th>
                                                      </Table.Tr>
                                                    </Table.Thead>
                                                    <Table.Tbody>
                                                      {(detail.alert.evidences as Record<string, unknown>[]).map((ev, idx) => (
                                                        <Table.Tr key={idx}>
                                                          <Table.Td>
                                                            <Text size="xs" c="dimmed">
                                                              {ev.ts ? dayjs(String(ev.ts)).format('MM/DD HH:mm:ss') : '—'}
                                                            </Text>
                                                          </Table.Td>
                                                          <Table.Td>
                                                            <Text size="xs" ff="monospace">
                                                              {[ev.user, ev.ip].filter(Boolean).join(' · ') || '—'}
                                                            </Text>
                                                          </Table.Td>
                                                          <Table.Td>
                                                            <Code>
                                                              {String(
                                                                ev.answer ??
                                                                  (Array.isArray(ev.ports)
                                                                    ? `ports: ${(ev.ports as number[]).join(', ')}`
                                                                    : ev.wrong_count
                                                                      ? `错答 ${ev.wrong_count} 次`
                                                                      : JSON.stringify(ev))
                                                              )}
                                                            </Code>
                                                          </Table.Td>
                                                        </Table.Tr>
                                                      ))}
                                                    </Table.Tbody>
                                                  </Table>
                                                </ScrollArea>
                                              </div>
                                            )}

                                          <div>
                                            <SectionTitle icon={mdiTimerSandComplete} text="交互埋点" />
                                            {detail.events.length === 0 ? (
                                              <Badge color="red" variant="light" radius="sm">
                                                该队在此题上零交互
                                              </Badge>
                                            ) : (
                                              <Group gap={6}>
                                                {detail.events.slice(0, 14).map((e, i) => (
                                                  <Badge
                                                    key={`${e.ts}-${i}`}
                                                    variant="light"
                                                    color="gray"
                                                    radius="sm"
                                                    leftSection={<Icon path={mdiCheck} size={0.6} />}
                                                  >
                                                    {dayjs(e.ts).format('MM/DD HH:mm:ss')} {KIND_NAMES[e.kind] ?? e.kind}
                                                    {e.ip ? ` (${e.ip})` : ''}
                                                  </Badge>
                                                ))}
                                              </Group>
                                            )}
                                          </div>

                                          {row.status !== 0 && (
                                            <>
                                              <Divider />
                                              <Group gap="xs" align="flex-start" wrap="nowrap">
                                                <ThemeIcon size="md" radius="xl" color="gray" variant="light">
                                                  <Icon path={mdiCheckCircleOutline} size={0.8} />
                                                </ThemeIcon>
                                                <Stack gap={2}>
                                                  <Text size="sm" fw={600}>
                                                    {row.resolution ?? ACTION_SHORT[row.action ?? ''] ?? '已处置'}
                                                  </Text>
                                                  {row.reason && (
                                                    <Text size="xs" c="dimmed">
                                                      理由：{row.reason}
                                                      {row.handledBy ? ` · 处置人 ${row.handledBy}` : ''}
                                                    </Text>
                                                  )}
                                                </Stack>
                                              </Group>
                                            </>
                                          )}
                                        </>
                                      ) : (
                                        <Group gap="xs">
                                          <Skeleton height={16} width={140} />
                                          <Skeleton height={16} width={220} />
                                        </Group>
                                      )}
                                    </Stack>
                                  </Box>
                                </Collapse>
                              </Table.Td>
                            </Table.Tr>
                          </Fragment>
                        )
                      })}
                    </Table.Tbody>
                  </Table>
                </ScrollArea>
              )}
            </Paper>
          </Tabs.Panel>

          <Tabs.Panel value="stats">
            <Stack gap="md">
              <Paper withBorder p="md" radius="md">
                <Group justify="space-between" mb="sm">
                  <Text fw={700} size="sm">
                    本场规则命中分布
                  </Text>
                  <Text size="xs" c="dimmed">
                    含历史与待处理
                  </Text>
                </Group>
                <Stack gap="sm">
                  {RULE_ORDER.map((rule) => {
                    const n = ruleCounts[rule] ?? 0
                    return (
                      <Group key={rule} gap="sm" wrap="nowrap">
                        <Text size="xs" w="12rem" fw={600}>
                          {RULE_NAMES[rule]}
                        </Text>
                        <Progress.Root size="lg" style={{ flex: 1 }} radius="xl">
                          <Progress.Section
                            value={(n / maxRuleCount) * 100}
                            color={n > 0 ? theme.primaryColor : 'gray'}
                            animated={n > 0}
                          />
                        </Progress.Root>
                        <Text size="xs" fw={700} w="2.5rem" ta="right">
                          {n}
                        </Text>
                      </Group>
                    )
                  })}
                </Stack>
              </Paper>
            </Stack>
          </Tabs.Panel>

          <Tabs.Panel value="whitelist">
            <Stack gap="md">
              <Paper withBorder p="md" radius="md">
                <Text size="sm" fw={700} mb="xs">
                  添加豁免白名单（测试队 / 裁判账号 / 校园网或线下赛共享 NAT 出口 IP 段）
                </Text>
                <Group align="flex-end" gap="xs" wrap="wrap">
                  <Select
                    label="类型"
                    size="xs"
                    w="10rem"
                    value={wlKind}
                    onChange={(v) => setWlKind(v ?? 'ip_cidr')}
                    data={[
                      { value: 'ip_cidr', label: 'IP / CIDR 网段' },
                      { value: 'team', label: '队伍 ID' },
                      { value: 'user', label: '用户 UUID' },
                    ]}
                  />
                  <TextInput
                    label="目标值"
                    size="xs"
                    w="16rem"
                    placeholder={wlKind === 'ip_cidr' ? '例如 10.10.0.0/16 或 1.2.3.4' : '填写 ID'}
                    value={wlTarget}
                    onChange={(e) => setWlTarget(e.currentTarget.value)}
                  />
                  <TextInput
                    label="备注"
                    size="xs"
                    w="14rem"
                    placeholder="例如：主赛场 NAT 出口 / 验题测试队"
                    value={wlNote}
                    onChange={(e) => setWlNote(e.currentTarget.value)}
                  />
                  <Switch
                    size="xs"
                    label="全局生效"
                    checked={wlGlobal}
                    onChange={(e) => setWlGlobal(e.currentTarget.checked)}
                    mb={6}
                  />
                  <Button size="xs" leftSection={<Icon path={mdiPlus} size={0.75} />} onClick={addWhitelist}>
                    添加
                  </Button>
                </Group>
              </Paper>

              <Paper withBorder radius="md">
                <Table highlightOnHover>
                  <Table.Thead>
                    <Table.Tr>
                      <Table.Th>作用域</Table.Th>
                      <Table.Th>类型</Table.Th>
                      <Table.Th>目标</Table.Th>
                      <Table.Th>备注</Table.Th>
                      <Table.Th>创建人</Table.Th>
                      <Table.Th w="4rem">操作</Table.Th>
                    </Table.Tr>
                  </Table.Thead>
                  <Table.Tbody>
                    {(whitelist ?? []).length === 0 ? (
                      <Table.Tr>
                        <Table.Td colSpan={6}>
                          <Text size="xs" c="dimmed" ta="center" py="md">
                            暂无白名单记录
                          </Text>
                        </Table.Td>
                      </Table.Tr>
                    ) : (
                      (whitelist ?? []).map((w) => (
                        <Table.Tr key={w.id}>
                          <Table.Td>
                            <Badge size="xs" color={w.gameId === 0 ? 'blue' : 'gray'} variant="light">
                              {w.gameId === 0 ? '全局' : `比赛 #${w.gameId}`}
                            </Badge>
                          </Table.Td>
                          <Table.Td>
                            <Badge size="xs" variant="outline">
                              {w.kind}
                            </Badge>
                          </Table.Td>
                          <Table.Td>
                            <Code>{w.target}</Code>
                          </Table.Td>
                          <Table.Td>
                            <Text size="xs">{w.note || '—'}</Text>
                          </Table.Td>
                          <Table.Td>
                            <Text size="xs" c="dimmed">
                              {w.createdBy || '—'}
                            </Text>
                          </Table.Td>
                          <Table.Td>
                            <ActionIcon size="sm" color="red" variant="subtle" onClick={() => removeWhitelist(w.id)}>
                              <Icon path={mdiDeleteOutline} size={0.8} />
                            </ActionIcon>
                          </Table.Td>
                        </Table.Tr>
                      ))
                    )}
                  </Table.Tbody>
                </Table>
              </Paper>
            </Stack>
          </Tabs.Panel>

          <Tabs.Panel value="settings">
            <Stack gap="md">
              <Paper withBorder p="sm" radius="md" bg="var(--mantine-color-default-hover)">
                <Group gap="xs" wrap="nowrap">
                  <ThemeIcon size="sm" radius="xl" variant="light" color={theme.primaryColor}>
                    <Icon path={mdiCogOutline} size={0.7} />
                  </ThemeIcon>
                  <Text size="xs" c="dimmed">
                    所有阈值与自动隔离策略保存后 5 秒内生效，直接写库，无需重启服务。
                  </Text>
                </Group>
              </Paper>
              <ScrollArea h="calc(100vh - 430px)" offsetScrollbars>
                <Stack gap="md">
                  {SETTING_GROUPS.map((group) => {
                    const groupItems = (settings ?? []).filter((s) => s.key.startsWith(group.prefix))
                    if (!groupItems.length) return null
                    return (
                      <Paper key={group.prefix} withBorder radius="md" p="sm">
                        <Group gap="xs" mb="xs" wrap="nowrap">
                          <ThemeIcon size="sm" radius="md" variant="light" color={group.color}>
                            <Icon path={group.icon} size={0.7} />
                          </ThemeIcon>
                          <Text size="sm" fw={700}>
                            {group.title}
                          </Text>
                          <Badge size="xs" variant="light" color="gray">
                            {groupItems.length}
                          </Badge>
                          <Text size="xs" c="dimmed" className={tableClasses.overflow}>
                            {group.hint}
                          </Text>
                        </Group>
                        <Stack gap={6}>
                          {groupItems.map((item) => (
                            <SettingRow key={item.key} item={item} onSave={saveSettings} />
                          ))}
                        </Stack>
                      </Paper>
                    )
                  })}
                </Stack>
              </ScrollArea>
            </Stack>
          </Tabs.Panel>
        </Tabs>
      </Stack>

      <Modal
        opened={opened}
        onClose={close}
        title={batchMode ? `批量反作弊处置（已选 ${selectedIds.length} 条）` : '反作弊处置'}
        centered
        radius="md"
      >
        <Stack gap="sm">
          {!batchMode && picked && (
            <Paper withBorder p="sm" radius="sm">
              <Group gap={6} mb={4}>
                <Badge size="sm" color={levelColor(picked.level)} variant="filled">
                  {LEVEL_LABELS[picked.level]}
                </Badge>
                <Badge size="sm" color="gray" variant="light">
                  风险 {picked.score}
                </Badge>
                <Text size="xs" fw={700}>
                  {RULE_SHORT[picked.rule] ?? picked.rule}
                </Text>
              </Group>
              <Text size="xs" c="dimmed">
                {picked.title}
              </Text>
            </Paper>
          )}

          <Select
            label="处置动作"
            description={ACTION_DESC[action]}
            data={Object.entries(ACTION_NAMES)
              .filter(([k]) => (!batchMode ? true : k !== 'lock_user'))
              .map(([value, label]) => ({ value, label }))}
            value={action}
            onChange={(v) => setAction(v ?? 'warn')}
            allowDeselect={false}
          />

          {!batchMode && action === 'lock_user' && picked && (
            <MultiSelect
              label="处置账号（支持多选）"
              description="仅封禁选中的账号，队伍其他成员不受影响"
              placeholder="选择一个或多个要封禁的账号"
              value={targetUsers}
              onChange={setTargetUsers}
              data={[
                ...(logs[picked.id]?.members ?? []),
                ...(logs[picked.id]?.source_members ?? []),
              ].map((m) => ({
                value: m.user_id,
                label: `${m.user_name}（${m.ip || '未知 IP'}）`,
              }))}
            />
          )}

          {(batchMode || hasSourceTeam) && action !== 'lock_user' && action !== 'mark_cheat' && (
            <Checkbox
              label="同时处置源队伍"
              checked={includeSourceTeam}
              onChange={(e) => setIncludeSourceTeam(e.currentTarget.checked)}
            />
          )}

          {action !== 'ignore' && action !== 'release' && (
            <Checkbox
              label="同步发布全场公告"
              checked={broadcastNotice}
              onChange={(e) => setBroadcastNotice(e.currentTarget.checked)}
            />
          )}

          <Textarea
            label="处置理由"
            description="写入处置流水与回执（忽略/放行/撤销可留空）"
            placeholder="例如：提交了其他队伍的动态 flag，证据见涉案日志"
            value={reason}
            onChange={(e) => setReason(e.currentTarget.value)}
            autosize
            minRows={2}
          />

          <Group justify="flex-end" gap="xs">
            <Button variant="default" onClick={close}>
              取消
            </Button>
            <Button
              color={action === 'release' || action === 'ignore' ? 'teal' : 'red'}
              loading={busy}
              leftSection={<Icon path={mdiCheck} size={1} />}
              onClick={submitHandle}
            >
              确认执行
            </Button>
          </Group>
        </Stack>
      </Modal>
    </>
  )

  if (mode !== 'settings') return content

  return (
    <WithGameEditTab
      headProps={{ justify: 'apart' }}
      contentPos="right"
      isLoading={isLoading}
      head={
        <Group gap="sm">
          <ThemeIcon size="lg" radius="md" variant="light" color={pending > 0 ? 'red' : 'teal'}>
            <Icon path={mdiShieldBugOutline} size={1.1} />
          </ThemeIcon>
          <Stack gap={0}>
            <Title order={4}>反作弊监控</Title>
            <Text size="xs" c="dimmed">
              支持自动队伍隔离 · 实时全局告警 · 批量与双边处置
            </Text>
          </Stack>
        </Group>
      }
    >
      {content}
    </WithGameEditTab>
  )
}

const MemberGroupHeader: FC<{ color: string; label: string; team: string; count: number }> = ({
  color,
  label,
  team,
  count,
}) => (
  <Group gap={6} wrap="nowrap" mt={2}>
    <Badge size="xs" color={color} variant="filled">
      {label}
    </Badge>
    <Text size="xs" fw={700} className={tableClasses.overflow}>
      {team}
    </Text>
    <Text size="xs" c="dimmed">
      {count} 人
    </Text>
  </Group>
)

const MemberRow: FC<{
  row: AcAlert
  member: AcMember
  victim?: boolean
  checked: boolean
  onToggle: () => void
  submitter: string
  onHandle: (row: AcAlert, action: string, userIds?: string[]) => void
}> = ({ row, member, victim, checked, onToggle, submitter, onHandle }) => {
  const theme = useMantineTheme()
  const isSubmitter = !victim && member.user_name === submitter
  return (
    <Paper withBorder p="xs" radius="sm">
      <Group justify="space-between" wrap="nowrap" gap="xs">
        <Group gap={8} wrap="nowrap" style={{ minWidth: 0 }}>
          <Checkbox size="xs" checked={checked} disabled={member.banned} onChange={onToggle} />
          <ThemeIcon
            size="md"
            radius="xl"
            variant="light"
            color={member.banned ? 'red' : victim ? 'blue' : isSubmitter ? 'orange' : theme.primaryColor}
          >
            <Text size="xs" fw={800}>
              {member.user_name.slice(0, 1).toUpperCase()}
            </Text>
          </ThemeIcon>
          <Stack gap={0} style={{ minWidth: 0 }}>
            <Group gap={6} wrap="nowrap">
              <Text size="sm" fw={700} ff="monospace">
                {member.user_name}
              </Text>
              {isSubmitter && (
                <Badge size="xs" color="orange" variant="light">
                  提交者
                </Badge>
              )}
              {victim && (
                <Badge size="xs" color="blue" variant="light">
                  源队伍
                </Badge>
              )}
              {member.banned && (
                <Badge size="xs" color="red" variant="filled">
                  已封禁
                </Badge>
              )}
            </Group>
            <Text size="xs" c="dimmed" ff="monospace">
              {member.ip || '未知 IP'} · 提交 {member.submissions} 次
            </Text>
          </Stack>
        </Group>
        <Group gap={4} wrap="nowrap">
          <Button
            size="compact-xs"
            color="red"
            variant="light"
            disabled={member.banned}
            onClick={() => onHandle(row, 'lock_user', [member.user_id])}
          >
            封禁
          </Button>
          <Button size="compact-xs" variant="subtle" onClick={() => onHandle(row, 'warn')}>
            警告
          </Button>
        </Group>
      </Group>
    </Paper>
  )
}

const SectionTitle: FC<{ icon: string; text: string }> = ({ icon, text }) => (
  <Group gap={6} mb={6} wrap="nowrap">
    <Icon path={icon} size={0.7} />
    <Text size="xs" fw={800} tt="uppercase" c="dimmed">
      {text}
    </Text>
  </Group>
)

const StatCard: FC<{
  icon: string
  label: string
  value: number | string
  hint: string
  color: string
  active?: boolean
  onClick?: () => void
}> = ({ icon, label, value, hint, color, active, onClick }) => (
  <Paper
    withBorder
    p="sm"
    radius="md"
    onClick={onClick}
    style={{
      cursor: onClick ? 'pointer' : undefined,
      borderColor: active ? `var(--mantine-color-${color}-filled)` : undefined,
      boxShadow: active ? `0 0 0 1px var(--mantine-color-${color}-filled)` : undefined,
      transition: 'box-shadow 150ms ease, border-color 150ms ease',
    }}
  >
    <Group justify="space-between" gap={4} wrap="nowrap">
      <Text size="xs" fw={700} c="dimmed" tt="uppercase">
        {label}
      </Text>
      <ThemeIcon size="sm" radius="xl" variant="light" color={color}>
        <Icon path={icon} size={0.65} />
      </ThemeIcon>
    </Group>
    <Text fz={26} fw={800} lh={1.15} mt={2}>
      {value}
    </Text>
    <Text size="xs" c="dimmed" lineClamp={1}>
      {hint}
    </Text>
  </Paper>
)

const SETTING_GROUPS: { prefix: string; title: string; hint: string; icon: string; color: string }[] = [
  { prefix: 'quarantine.', title: '自动风控隔离', hint: '命中高危规则后自动暂停队伍操作并展示核查等待页', icon: mdiShieldLockOutline, color: 'red' },
  { prefix: 'rules.', title: '检测规则', hint: '命中即进入告警队列并实时推送给管理员', icon: mdiShieldAlertOutline, color: 'orange' },
  { prefix: 'limits.', title: '提交限速', hint: '按队伍、按题目执行真限速并弹出小弹窗提醒', icon: mdiTimerSandComplete, color: 'yellow' },
  { prefix: 'honeypot.', title: '防扫端口蜜罐联动', hint: '旁路蜜罐服务回调 D05 规则所需的鉴权密钥', icon: mdiShieldBugOutline, color: 'violet' },
  { prefix: 'alert.', title: '告警队列', hint: '队列容量与提醒节奏', icon: mdiAlertDecagramOutline, color: 'blue' },
]

const SETTING_META: Record<string, { label: string; hint: string; unit?: string }> = {
  'quarantine.enabled': { label: '启用自动队伍隔离', hint: '高危告警触发时自动将涉事队伍切入“等待工作人员处理”页面' },
  'quarantine.auto_rules': { label: '自动隔离规则列表', hint: 'JSON 数组，例如 ["D01","D05"]（D04 始终仅告警限速不隔离）' },
  'quarantine.score_threshold': { label: '自动隔离风险分阈值', hint: '风险分达到此值即触发隔离（0 表示禁用分数触发）', unit: '0-100' },
  'quarantine.destroy_containers': { label: '隔离时自动销毁容器', hint: '进入隔离态时立即销毁该队伍正在运行的动态容器' },
  'quarantine.contact_hint': { label: '选手隔离页提示文案', hint: '展示在选手风控核查页上的申诉或联系裁判指引' },
  'rules.d01.enabled': { label: 'D01 盗用他人 flag', hint: '同一场比赛里提交了别的队伍的动态 flag' },
  'rules.d01.score': { label: 'D01 风险分', hint: '命中后写入告警的风险分', unit: '0-100' },
  'rules.d01b.enabled': { label: 'D01b 跨题复用 flag', hint: '通过了不同题目或提交了他队跨题 flag（手滑错填自己其他题 flag 不误报）' },
  'rules.d01b.score': { label: 'D01b 风险分', hint: '命中后写入告警的风险分', unit: '0-100' },
  'rules.d01c.enabled': { label: 'D01c 零交互直提 & 极速秒杀', hint: '未查看题目/未下载附件即通过静态题，或看题后极短时间秒杀' },
  'rules.d01c.score': { label: 'D01c 风险分', hint: '命中后写入告警的风险分', unit: '0-100' },
  'rules.d01c.min_solve_seconds': { label: 'D01c 极速秒杀阈值', hint: '首次看题到 AC 低于此秒数触发可疑告警（0 表示关闭）', unit: '秒' },
  'rules.d01c.min_score_for_fast': { label: 'D01c 极速秒杀最低题分', hint: '初始分值低于此值的签到/热身题跳过极速秒杀检测（0 对全题生效）', unit: '分' },
  'rules.d04.enabled': { label: 'D04 高频错答爆破', hint: '窗口内错答超限告警并向选手推送小弹窗警告' },
  'rules.d04.score': { label: 'D04 风险分', hint: '命中后写入告警的风险分', unit: '0-100' },
  'rules.d04.per_challenge_wrong_threshold': { label: 'D04 单题错答触发次数', hint: '窗口内对同一道题错答多少次触发警告', unit: '次' },
  'rules.d04.wrong_threshold': { label: 'D04 全队总错答触发次数', hint: '窗口内全队所有题合计错答多少次触发警告', unit: '次' },
  'rules.d04.window_minutes': { label: 'D04 统计窗口', hint: '统计错答的时间窗口', unit: '分钟' },
  'rules.d05.enabled': { label: 'D05 蜜罐端口扫描检测', hint: '接收旁路蜜罐服务回调，精准抓 AI/工具扫端口（自动识别共享 NAT 防误杀）' },
  'rules.d05.score': { label: 'D05 风险分', hint: '命中后写入告警的风险分', unit: '0-100' },
  'limits.total_per_challenge': { label: '单题提交总上限', hint: '一支队伍对一道题最多允许提交多少次（0 不限）', unit: '次' },
  'limits.window_count': { label: '窗口内提交上限', hint: '限速窗口内允许对单题提交的次数（0 不限）', unit: '次' },
  'limits.window_minutes': { label: '限速窗口', hint: '统计提交限速的时长', unit: '分钟' },
  'honeypot.shared_secret': { label: '蜜罐回调密钥', hint: '与 Deploy/honeypot 环境变量 HONEYPOT_SECRET 保持一致' },
  'alert.queue_cap': { label: '待处理队列上限', hint: '单次展示上限', unit: '条' },
  'alert.reopen_seconds': { label: '未处理重弹间隔', hint: '告警未处置时的提醒间隔', unit: '秒' },
}

const SettingRow: FC<{ item: SettingItem; onSave: (key: string, value: string) => void }> = ({ item, onSave }) => {
  const [value, setValue] = useState(item.value)
  const meta = SETTING_META[item.key]
  const isBool = item.value === 'true' || item.value === 'false'
  const isNum = !isBool && /^-?\d+$/.test(item.value)
  const dirty = value !== item.value

  return (
    <Group
      wrap="nowrap"
      justify="space-between"
      align="center"
      gap="sm"
      p={8}
      style={{ borderRadius: 6, background: 'var(--mantine-color-default-hover)' }}
    >
      <Stack gap={0} style={{ minWidth: 0, flex: 1 }}>
        <Group gap={6} wrap="nowrap">
          <Text size="sm" fw={600}>
            {meta?.label ?? item.key}
          </Text>
          {meta?.unit && (
            <Text size="xs" c="dimmed">
              {meta.unit}
            </Text>
          )}
        </Group>
        <Text size="xs" c="dimmed">
          {meta?.hint ?? item.key}
        </Text>
      </Stack>
      {isBool ? (
        <Switch
          checked={value === 'true'}
          onChange={(e) => setValue(e.currentTarget.checked ? 'true' : 'false')}
          size="sm"
          label={value === 'true' ? '开启' : '关闭'}
          labelPosition="left"
        />
      ) : isNum ? (
        <NumberInput size="xs" w="8rem" value={parseInt(value)} onChange={(v) => setValue(String(v ?? 0))} />
      ) : (
        <Textarea
          size="xs"
          w="20rem"
          autosize
          minRows={1}
          value={value}
          onChange={(e) => setValue(e.currentTarget.value)}
        />
      )}
      <Button
        size="compact-sm"
        variant={dirty ? 'light' : 'subtle'}
        disabled={!dirty}
        onClick={() => onSave(item.key, value)}
      >
        {dirty ? '保存' : '已保存'}
      </Button>
    </Group>
  )
}
