import {
  ActionIcon,
  Badge,
  Box,
  Button,
  Center,
  Code,
  Collapse,
  Divider,
  Grid,
  Group,
  LoadingOverlay,
  Modal,
  NumberInput,
  Paper,
  Progress,
  Radio,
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
  ThemeIcon,
  Title,
  Tooltip,
  useMantineTheme,
} from '@mantine/core'
import { useDisclosure } from '@mantine/hooks'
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
  mdiEyeOffOutline,
  mdiFileDocumentOutline,
  mdiRefresh,
  mdiShieldAlertOutline,
  mdiShieldBugOutline,
  mdiTimerSandComplete,
} from '@mdi/js'
import { Icon } from '@mdi/react'
import cx from 'clsx'
import dayjs from 'dayjs'
import { FC, useEffect, useMemo, useRef, useState } from 'react'
import useSWR from 'swr'
import { WithGameEditTab } from '@Components/admin/WithGameEditTab'
import tableClasses from '@Styles/Table.module.css'

interface AcAlert {
  id: number
  gameId: number
  level: string
  rule: string
  subjectType: number
  subjectId: string
  subjectName?: string | null
  score: number
  title: string
  detail?: Record<string, unknown> | null
  status: number
  ackBy?: string | null
  handledBy?: string | null
  action?: string | null
  reason?: string | null
  resolution?: string | null
  raisedAt: string
}

interface AlertsResp {
  pending: number
  total: number
  items: AcAlert[]
}

interface SettingItem {
  key: string
  value: string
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
  D04: '连续错答爆破',
}

const RULE_NAMES: Record<string, string> = {
  D01: 'D01 提交他队动态 flag',
  D01b: 'D01b 跨题复用 flag',
  D01c: 'D01c 静态题零交互直提',
  D04: 'D04 连续错答爆破',
}

const RULE_ORDER = ['D01', 'D01b', 'D01c', 'D04']

const ACTION_DESC: Record<string, string> = {
  ignore: '记录归档，不做任何处置',
  warn: '留痕并通知，成绩不动',
  suspend: '移出排行榜，可撤销',
  lock_team: '禁止启动容器与继续提交',
  mark_cheat: '把该次提交标记为作弊',
  lock_user: '仅封禁选中账号，队伍其他人不受影响',
  restore: '按处置记录回滚上一次动作',
}

const ACTION_NAMES: Record<string, string> = {
  ignore: '忽略',
  warn: '警告',
  suspend: '停赛',
  lock_team: '锁定队伍',
  mark_cheat: '标记作弊',
  lock_user: '封禁账号',
  restore: '撤销处置',
}

const ACTION_SHORT: Record<string, string> = {
  ignore: '已忽略',
  warn: '已警告',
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

const post = async (url: string, body?: unknown) => {
  const resp = await fetch(url, {
    method: 'POST',
    credentials: 'same-origin',
    headers: { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body),
  })
  const data = await resp.json().catch(() => ({}))
  return { ok: resp.ok, status: resp.status, data }
}

const put = async (url: string, body: unknown) => {
  const resp = await fetch(url, {
    method: 'PUT',
    credentials: 'same-origin',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  })
  const data = await resp.json().catch(() => ({}))
  return { ok: resp.ok, status: resp.status, data }
}

export const AnticheatPanel: FC<{ gameId: number; mode?: 'alerts' | 'settings' }> = ({
  gameId,
  mode = 'alerts',
}) => {
  const theme = useMantineTheme()
  const brand = theme.colors[theme.primaryColor]?.[6]

  const [tab, setTab] = useState<string | null>(mode === 'settings' ? 'settings' : 'alerts')
  const [level, setLevel] = useState<string>('all')
  const [state, setState] = useState<string>('all')
  const [page, setPage] = useState(1)
  const [expanded, setExpanded] = useState<number | null>(null)
  const [logs, setLogs] = useState<Record<number, AcLogs>>({})
  const [picked, setPicked] = useState<AcAlert | null>(null)
  const [action, setAction] = useState<string>('suspend')
  const [targetUser, setTargetUser] = useState<string | null>(null)
  const [reason, setReason] = useState('')
  const [opened, { open, close }] = useDisclosure(false)
  const [busy, setBusy] = useState(false)
  const lastPending = useRef<number>(-1)

  const { data, mutate, isLoading } = useSWR<AlertsResp>(
    gameId > 0 ? `/api/admin/anticheat/alerts?gameId=${gameId}` : null,
    { refreshInterval: 30000 }
  )
  const { data: stats } = useSWR<any>(gameId > 0 ? `/api/admin/anticheat/stats?gameId=${gameId}` : null, {
    refreshInterval: 60000,
  })
  const { data: settings, mutate: mutateSettings } = useSWR<SettingItem[]>(
    gameId > 0 ? '/api/admin/anticheat/settings' : null
  )

  const items = data?.items ?? []
  const pending = data?.pending ?? 0
  const handled = items.length - pending

  useEffect(() => {
    if (isLoading) return
    if (lastPending.current >= 0 && pending > lastPending.current) {
      showNotification({
        color: 'red',
        title: '反作弊告警',
        message: `新增 ${pending - lastPending.current} 条待处理告警，请立即处置`,
        icon: <Icon path={mdiShieldAlertOutline} size={1} />,
        autoClose: false,
        withCloseButton: true,
      })
    }
    lastPending.current = pending
  }, [pending, isLoading])

  const ruleCounts = useMemo(() => {
    const map: Record<string, number> = {}
    items.filter((r) => r.status === 0).forEach((r) => (map[r.rule] = (map[r.rule] ?? 0) + 1))
    return map
  }, [items])

  const maxRuleCount = Math.max(1, ...Object.values(ruleCounts))

  const filtered = useMemo(
    () =>
      items.filter((row) => {
        if (level !== 'all' && row.level !== level) return false
        if (state === 'pending' && row.status !== 0) return false
        if (state === 'done' && row.status === 0) return false
        return true
      }),
    [items, level, state]
  )

  const maxPage = Math.max(1, Math.ceil(filtered.length / ITEM_COUNT_PER_PAGE))
  const rows = filtered.slice((page - 1) * ITEM_COUNT_PER_PAGE, page * ITEM_COUNT_PER_PAGE)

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
      const data = (await resp.json()) as AcLogs
      setLogs((prev) => ({ ...prev, [row.id]: data }))
    } catch (e) {
      showNotification({ color: 'red', title: '读取涉案日志失败', message: String(e) })
    }
  }


  const openHandle = (row: AcAlert, presetAction?: string, presetUser?: string | null) => {
    setPicked(row)
    setAction(presetAction ?? (row.rule === 'D04' ? 'warn' : 'suspend'))
    setTargetUser(presetUser ?? null)
    setReason('')
    open()
  }

  const submitHandle = async () => {
    if (!picked) return
    setBusy(true)
    try {
      const r = await post(`/api/admin/anticheat/alerts/${picked.id}/handle`, {
        action,
        reason,
        userId: action === 'lock_user' ? targetUser : null,
      })
      if (!r.ok) {
        showNotification({ color: 'red', title: '处置失败', message: (r.data as any)?.message ?? `HTTP ${r.status}` })
        return
      }
      showNotification({
        color: 'red',
        title: '反作弊处置生效',
        message: `[${RULE_NAMES[picked.rule] ?? picked.rule}] ${text(picked, 'team') || picked.subjectName} — ${
          (r.data as any)?.resolution ?? '已处置'
        }`,
        autoClose: false,
        withCloseButton: true,
      })
      close()
      setLogs((prev) => {
        const next = { ...prev }
        delete next[picked.id]
        return next
      })
      await mutate()
    } finally {
      setBusy(false)
    }
  }

  const doRestore = async (row: AcAlert) => {
    setBusy(true)
    try {
      const r = await post(`/api/admin/anticheat/alerts/${row.id}/handle`, {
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
        withCloseButton: true,
      })
      setLogs((prev) => {
        const next = { ...prev }
        delete next[row.id]
        return next
      })
      await mutate()
    } finally {
      setBusy(false)
    }
  }

  const saveSettings = async (key: string, value: string) => {
    const r = await put('/api/admin/anticheat/settings', [{ key, value }])
    if (!r.ok) {
      showNotification({ color: 'red', title: '保存失败', message: (r.data as any)?.message ?? `HTTP ${r.status}` })
      return
    }
    await mutateSettings()
  }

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
              setPage(1)
              setTab('alerts')
            }}
          />
          <StatCard
            icon={mdiCheckCircleOutline}
            label="已处置"
            value={handled}
            hint="含忽略与撤销"
            color="teal"
            active={state === 'done'}
            onClick={() => {
              setState(state === 'done' ? 'all' : 'done')
              setPage(1)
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
            icon={mdiAccountMultipleOutline}
            label="命中队伍"
            value={new Set(items.map((r) => r.subjectId)).size}
            hint="去重后"
            color="orange"
            onClick={() => {
              setLevel('all')
              setState('all')
              setPage(1)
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
            {mode !== 'alerts' && (
              <Tabs.Tab value="settings" leftSection={<Icon path={mdiCogOutline} size={1} />}>
                配置
              </Tabs.Tab>
            )}
          </Tabs.List>

          <Tabs.Panel value="alerts">
            <Group justify="space-between" mb="sm" wrap="nowrap" gap="sm">
              <Group gap="xs" wrap="nowrap">
                <SegmentedControl
                  size="xs"
                  color={theme.primaryColor}
                  bg="transparent"
                  value={level}
                  onChange={(v) => {
                    setLevel(v)
                    setPage(1)
                  }}
                  data={[
                    { value: 'all', label: '全部' },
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
                  onChange={(v) => {
                    setState(v)
                    setPage(1)
                  }}
                  data={[
                    { value: 'all', label: '不限' },
                    { value: 'pending', label: '待处理' },
                    { value: 'done', label: '已处置' },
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
                <Text fw={700} size="xs" w="3.2rem" ta="center">
                  {page} / {maxPage}
                </Text>
                <ActionIcon variant="default" size="md" disabled={page >= maxPage} onClick={() => setPage(page + 1)}>
                  <Icon path={mdiArrowRightBold} size={0.8} />
                </ActionIcon>
              </Group>
            </Group>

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
                    </Text>
                  </Group>
                  <Text size="xs" c="dimmed">
                    共 {filtered.length} 条 · 每页 {ITEM_COUNT_PER_PAGE}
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
                <Center mih="calc(100vh - 420px)">
                  <Stack align="center" gap={6}>
                    <ThemeIcon size={56} radius="xl" variant="light" color="teal">
                      <Icon path={mdiEyeOffOutline} size={1.8} />
                    </ThemeIcon>
                    <Text fw={600}>没有符合条件的告警</Text>
                    <Text size="xs" c="dimmed">
                      换一个级别或状态筛选，或等待新的判题事件
                    </Text>
                  </Stack>
                </Center>
              ) : (
                <ScrollArea h="calc(100vh - 420px)" offsetScrollbars scrollbarSize={4}>
                  <Table className={cx(tableClasses.table, tableClasses.fixed)} highlightOnHover verticalSpacing={6}>
                    <Table.Thead>
                      <Table.Tr>
                        <Table.Th w="2rem" />
                        <Table.Th w="7.5rem">时间</Table.Th>
                        <Table.Th w="7rem">原始队伍</Table.Th>
                        <Table.Th w="1.2rem" />
                        <Table.Th w="7rem">提交队伍</Table.Th>
                        <Table.Th w="6rem" visibleFrom="md">
                          提交用户
                        </Table.Th>
                        <Table.Th w="6rem">题目</Table.Th>
                        <Table.Th w="100%">flag</Table.Th>
                        <Table.Th w="8rem">被监控原因</Table.Th>
                        <Table.Th w="4rem">级别</Table.Th>
                        <Table.Th w="5rem">状态</Table.Th>
                        <Table.Th w="7rem">操作</Table.Th>
                      </Table.Tr>
                    </Table.Thead>
                    <Table.Tbody>
                      {rows.map((row) => {
                        const open = expanded === row.id
                        const detail = logs[row.id]
                        const shadow = theme.colors[levelColor(row.level)]?.[6]
                        return (
                          <>
                            <Table.Tr
                              key={row.id}
                              style={{
                                cursor: 'pointer',
                                borderLeft: `3px solid ${row.status === 0 ? shadow : 'transparent'}`,
                                opacity: row.status === 0 ? 1 : 0.72,
                              }}
                              onClick={() => loadLogs(row)}
                            >
                              <Table.Td>
                                <ActionIcon variant="subtle" size="sm" color="gray">
                                  <Icon path={open ? mdiChevronDown : mdiChevronRight} size={0.9} />
                                </ActionIcon>
                              </Table.Td>
                              <Table.Td>
                                <Badge size="sm" variant="light" color="indigo" fullWidth>
                                  {dayjs(row.raisedAt).format('MM/DD HH:mm:ss')}
                                </Badge>
                              </Table.Td>
                              <Table.Td>
                                <Text ff="monospace" size="sm" fw={600} className={tableClasses.overflow}>
                                  {text(row, 'source_team') || '—'}
                                </Text>
                              </Table.Td>
                              <Table.Td>
                                <Text c="dimmed" size="sm">
                                  »
                                </Text>
                              </Table.Td>
                              <Table.Td>
                                <Text ff="monospace" size="sm" fw={700} className={tableClasses.overflow}>
                                  {text(row, 'team') || row.subjectName || row.subjectId}
                                </Text>
                              </Table.Td>
                              <Table.Td visibleFrom="md">
                                <Text ff="monospace" size="sm" className={tableClasses.overflow}>
                                  {text(row, 'user')}
                                </Text>
                              </Table.Td>
                              <Table.Td>
                                <Text size="sm" className={tableClasses.overflow}>
                                  {text(row, 'challenge')}
                                </Text>
                              </Table.Td>
                              <Table.Td>
                                <Text ff="monospace" size="sm" c="dimmed" className={tableClasses.overflow}>
                                  {text(row, 'answer')}
                                </Text>
                              </Table.Td>
                              <Table.Td>
                                <Tooltip label={row.title} multiline w={320} withArrow>
                                  <Badge size="sm" color={levelColor(row.level)} variant="light" radius="sm">
                                    {RULE_SHORT[row.rule] ?? row.rule}
                                  </Badge>
                                </Tooltip>
                              </Table.Td>
                              <Table.Td>
                                <Badge size="sm" color={levelColor(row.level)} variant="filled" radius="sm">
                                  {LEVEL_LABELS[row.level] ?? row.level}
                                </Badge>
                              </Table.Td>
                              <Table.Td>
                                {row.status === 0 ? (
                                  <Badge size="sm" color="red" variant="filled">
                                    待处理
                                  </Badge>
                                ) : (
                                  <Badge size="sm" color="gray" variant="light">
                                    {ACTION_SHORT[row.action ?? ''] ?? '已处置'}
                                  </Badge>
                                )}
                              </Table.Td>
                              <Table.Td onClick={(e) => e.stopPropagation()}>
                                <Group gap={4} wrap="nowrap">
                                  {row.status === 0 ? (
                                    <Button
                                      size="compact-xs"
                                      color={levelColor(row.level)}
                                      variant="light"
                                      onClick={() => openHandle(row)}
                                    >
                                      处置
                                    </Button>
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
                            <Table.Tr key={`${row.id}-detail`}>
                              <Table.Td colSpan={12} p={0} style={{ border: open ? undefined : 'none' }}>
                                <Collapse expanded={open}>
                                  <Box
                                    p="md"
                                    style={{ background: 'var(--mantine-color-default-hover)', borderLeft: `3px solid ${shadow}` }}
                                  >
                                    <Stack gap="md">
                                      <Group gap="xs" wrap="nowrap">
                                        <Badge color={levelColor(row.level)} variant="filled">
                                          风险 {row.score}
                                        </Badge>
                                        <Badge color="gray" variant="light">
                                          {RULE_NAMES[row.rule] ?? row.rule}
                                        </Badge>
                                        <Text size="sm" fw={600} className={tableClasses.overflow}>
                                          {row.title}
                                        </Text>
                                      </Group>

                                      {detail ? (
                                        <>
                                          <Grid align="flex-start">
                                            <Grid.Col span={{ base: 12, lg: 7 }}>
                                              <SectionTitle
                                                icon={mdiAccountMultipleOutline}
                                                text={`涉案账号 ${detail.members.length + (detail.source_members?.length ?? 0)}`}
                                              />
                                              <Stack gap={8}>
                                                <MemberGroupHeader
                                                  color="orange"
                                                  label="作案队伍"
                                                  team={text(row, 'team') || row.subjectName || '未知队伍'}
                                                  count={detail.members.length}
                                                />
                                                {detail.members.map((m) => (
                                                  <MemberRow
                                                    key={m.user_id}
                                                    row={row}
                                                    member={m}
                                                    submitter={text(row, 'user')}
                                                    onHandle={openHandle}
                                                  />
                                                ))}
                                                {(detail.source_members?.length ?? 0) > 0 && (
                                                  <>
                                                    <MemberGroupHeader
                                                      color="blue"
                                                      label="受害队伍"
                                                      team={detail.source_team || `#${detail.source_team_id ?? 0}`}
                                                      count={detail.source_members!.length}
                                                    />
                                                    {detail.source_members!.map((m) => (
                                                      <MemberRow
                                                        key={`v-${m.user_id}`}
                                                        row={row}
                                                        member={m}
                                                        victim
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
                                              <ScrollArea h={Math.min(48 + detail.submissions.length * 34, 230)} offsetScrollbars>
                                                <Table fz="xs" highlightOnHover>
                                                  <Table.Thead>
                                                    <Table.Tr>
                                                      <Table.Th>时间</Table.Th>
                                                      <Table.Th>队伍</Table.Th>
                                                      <Table.Th>账号</Table.Th>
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
                                                          <Badge
                                                            size="xs"
                                                            variant="light"
                                                            color={
                                                              String(s.team_id) === String(row.subjectId) ? 'orange' : 'blue'
                                                            }
                                                          >
                                                            {s.team || `#${s.team_id}`}
                                                          </Badge>
                                                        </Table.Td>
                                                        <Table.Td>
                                                          <Text size="xs" ff="monospace">
                                                            {s.user}
                                                          </Text>
                                                        </Table.Td>
                                                        <Table.Td>
                                                          <Code
                                                            style={{
                                                              maxWidth: 160,
                                                              display: 'inline-block',
                                                              overflow: 'hidden',
                                                              textOverflow: 'ellipsis',
                                                              whiteSpace: 'nowrap',
                                                              verticalAlign: 'middle',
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

                                          <div>
                                            <SectionTitle icon={mdiTimerSandComplete} text="交互埋点" />
                                            {detail.events.length === 0 ? (
                                              <Badge color="red" variant="light" radius="sm">
                                                该队在此题上零交互 — 正是 D01c 的判据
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
                          </>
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
                    待处理告警的规则分布
                  </Text>
                  <Text size="xs" c="dimmed">
                    按当前比赛统计
                  </Text>
                </Group>
                <Stack gap="sm">
                  {RULE_ORDER.map((rule) => {
                    const n = ruleCounts[rule] ?? 0
                    return (
                      <Group key={rule} gap="sm" wrap="nowrap">
                        <Text size="xs" w="10rem" fw={600}>
                          {RULE_NAMES[rule]}
                        </Text>
                        <Progress.Root size="lg" style={{ flex: 1 }} radius="xl">
                          <Progress.Section
                            value={(n / maxRuleCount) * 100}
                            color={n > 0 ? theme.primaryColor : 'gray'}
                            animated={n > 0}
                          />
                        </Progress.Root>
                        <Text size="xs" fw={700} w="2rem" ta="right">
                          {n}
                        </Text>
                      </Group>
                    )
                  })}
                </Stack>
              </Paper>

              <SimpleGrid cols={{ base: 1, sm: 3 }} spacing="sm">
                <MiniStat label="本场提交总数" value={stats?.submissions ?? 0} color={theme.primaryColor} />
                <MiniStat label="告警总数" value={items.length} color="orange" />
                <MiniStat label="待处理" value={pending} color={pending > 0 ? 'red' : 'teal'} />
              </SimpleGrid>

              <Paper withBorder radius="md">
                <Table highlightOnHover>
                  <Table.Thead>
                    <Table.Tr>
                      <Table.Th>规则</Table.Th>
                      <Table.Th>级别</Table.Th>
                      <Table.Th>命中次数</Table.Th>
                      <Table.Th>最高分</Table.Th>
                    </Table.Tr>
                  </Table.Thead>
                  <Table.Tbody>
                    {(stats?.byRule ?? []).length === 0 ? (
                      <Table.Tr>
                        <Table.Td colSpan={4}>
                          <Text size="xs" c="dimmed" ta="center" py="md">
                            本场暂无命中记录
                          </Text>
                        </Table.Td>
                      </Table.Tr>
                    ) : (
                      (stats?.byRule ?? []).map((r: any) => (
                        <Table.Tr key={`${r.rule}-${r.level}`}>
                          <Table.Td>
                            <Text size="sm" fw={600}>
                              {RULE_NAMES[r.rule] ?? r.rule}
                            </Text>
                          </Table.Td>
                          <Table.Td>
                            <Badge color={levelColor(r.level)} variant="light" size="sm">
                              {LEVEL_LABELS[r.level] ?? r.level}
                            </Badge>
                          </Table.Td>
                          <Table.Td>{r.count}</Table.Td>
                          <Table.Td>
                            <Badge color="gray" variant="light" size="sm">
                              {r.max}
                            </Badge>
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
                    所有阈值保存后 5 秒内生效，直接写库，不需要重启服务。
                  </Text>
                </Group>
              </Paper>
              <ScrollArea h="calc(100vh - 430px)" offsetScrollbars>
                <Stack gap="md">
                  {SETTING_GROUPS.map((group) => {
                    const items = (settings ?? []).filter((s) => s.key.startsWith(group.prefix))
                    if (!items.length) return null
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
                            {items.length}
                          </Badge>
                          <Text size="xs" c="dimmed" className={tableClasses.overflow}>
                            {group.hint}
                          </Text>
                        </Group>
                        <Stack gap={6}>
                          {items.map((item) => (
                            <SettingRow key={item.key} item={item} onSave={saveSettings} />
                          ))}
                        </Stack>
                      </Paper>
                    )
                  })}
                  {!settings && (
                    <Stack gap={6}>
                      {Array.from({ length: 8 }).map((_, i) => (
                        <Skeleton key={i} height={44} radius="sm" />
                      ))}
                    </Stack>
                  )}
                </Stack>
              </ScrollArea>
            </Stack>
          </Tabs.Panel>
        </Tabs>
      </Stack>

      <Modal opened={opened} onClose={close} title="反作弊处置" centered radius="md">
        <Stack gap="sm">
          {picked && (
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
            data={Object.entries(ACTION_NAMES).map(([value, label]) => ({ value, label }))}
            value={action}
            onChange={(v) => setAction(v ?? 'warn')}
            allowDeselect={false}
          />

          {action === 'lock_user' && (
            <Select
              label="处置账号"
              description="多账号案件分别处置，只封选中账号"
              placeholder="选择要封禁的账号"
              value={targetUser}
              onChange={setTargetUser}
              data={(picked && logs[picked.id]?.members
                ? logs[picked.id].members
                : [{ user_id: '', user_name: text(picked ?? ({} as AcAlert), 'user'), ip: '' } as AcMember]
              ).map((m) => ({ value: m.user_id, label: `${m.user_name}（${m.ip || '未知 IP'}）` }))}
            />
          )}

          <Textarea
            label="处置理由"
            description="写进告警回执，处置后全员弹窗播报"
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
              color="red"
              loading={busy}
              leftSection={<Icon path={mdiCheck} size={1} />}
              onClick={submitHandle}
            >
              确认处置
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
              结束时自动归档 · 处置需人工确认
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
  submitter: string
  onHandle: (row: AcAlert, action: string, userId?: string | null) => void
}> = ({ row, member, victim, submitter, onHandle }) => {
  const theme = useMantineTheme()
  const isSubmitter = !victim && member.user_name === submitter
  return (
    <Paper withBorder p="xs" radius="sm">
      <Group justify="space-between" wrap="nowrap" gap="xs">
        <Group gap={8} wrap="nowrap" style={{ minWidth: 0 }}>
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
                  受害方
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
            onClick={() => onHandle(row, 'lock_user', member.user_id)}
          >
            封禁
          </Button>
          <Button size="compact-xs" variant="subtle" onClick={() => onHandle(row, 'warn', member.user_id)}>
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

const MiniStat: FC<{ label: string; value: number | string; color: string }> = ({ label, value, color }) => (
  <Paper withBorder p="sm" radius="md">
    <Text size="xs" c="dimmed" fw={700}>
      {label}
    </Text>
    <Group gap={6} align="baseline">
      <Text fz={22} fw={800}>
        {value}
      </Text>
      <Box w={6} h={6} bg={`var(--mantine-color-${color}-filled)`} style={{ borderRadius: 999 }} />
    </Group>
  </Paper>
)

const SETTING_GROUPS: { prefix: string; title: string; hint: string; icon: string; color: string }[] = [
  { prefix: 'rules.', title: '检测规则', hint: '命中即进入告警队列，分数越高越靠前', icon: mdiShieldAlertOutline, color: 'red' },
  { prefix: 'limits.', title: '提交限速', hint: '按队伍、按题目计数，超限仍记录证据', icon: mdiTimerSandComplete, color: 'orange' },
  { prefix: 'alert.', title: '告警与处置', hint: '队列容量与未处理告警的重弹节奏', icon: mdiAlertDecagramOutline, color: 'blue' },
]

const SETTING_META: Record<string, { label: string; hint: string; unit?: string }> = {
  'rules.d01.enabled': { label: 'D01 盗用他人 flag', hint: '同一场比赛里提交了别的队伍的动态 flag' },
  'rules.d01.score': { label: 'D01 风险分', hint: '命中后写入告警的风险分', unit: '0-100' },
  'rules.d01b.enabled': { label: 'D01b 跨题复用 flag', hint: '同一个 flag 通过了两道不同的题目' },
  'rules.d01b.score': { label: 'D01b 风险分', hint: '命中后写入告警的风险分', unit: '0-100' },
  'rules.d01c.enabled': { label: 'D01c 零交互直提', hint: '没看过题、没下附件、没开容器，一次提交就通过静态题' },
  'rules.d01c.score': { label: 'D01c 风险分', hint: '命中后写入告警的风险分', unit: '0-100' },
  'rules.d04.enabled': { label: 'D04 连续错答爆破', hint: '窗口内错误提交次数达到阈值' },
  'rules.d04.score': { label: 'D04 风险分', hint: '命中后写入告警的风险分', unit: '0-100' },
  'rules.d04.wrong_threshold': { label: 'D04 触发次数', hint: '窗口内错答多少次算爆破', unit: '次' },
  'rules.d04.window_minutes': { label: 'D04 统计窗口', hint: '只统计这段时间内的错答', unit: '分钟' },
  'limits.total_per_challenge': { label: '单题提交总上限', hint: '一支队伍对一道题最多提交多少次', unit: '次' },
  'limits.window_count': { label: '窗口内提交上限', hint: '限速窗口内允许的提交次数', unit: '次' },
  'limits.window_minutes': { label: '限速窗口', hint: '统计提交次数的时长', unit: '分钟' },
  'alert.queue_cap': { label: '待处理队列上限', hint: '超过后只落库不弹窗，避免刷屏', unit: '条' },
  'alert.reopen_seconds': { label: '未处理重弹间隔', hint: '告警没被处置时每隔多久重新提醒', unit: '秒' },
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
