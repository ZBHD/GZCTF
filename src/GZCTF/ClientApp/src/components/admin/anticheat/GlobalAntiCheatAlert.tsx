import * as signalR from '@microsoft/signalr'
import { ActionIcon, Affix, Badge, Group, Indicator, Paper, Stack, Text, Tooltip } from '@mantine/core'
import { showNotification } from '@mantine/notifications'
import { mdiShieldAlertOutline } from '@mdi/js'
import { Icon } from '@mdi/react'
import { FC, useCallback, useEffect, useState } from 'react'
import { useNavigate } from 'react-router'
import { RequireRole } from '@Components/WithRole'
import { useUserRole } from '@Hooks/useUser'
import { Role } from '@Api'

interface AlertPush {
  id: number
  gameId: number
  level: string
  rule: string
  subjectId: number
  subjectName: string
  score: number
  title: string
  quarantined: boolean
  raisedAt: string
}

interface SummaryResp {
  pending: number
  quarantinedCount: number
  recent: AlertPush[]
}

export const GlobalAntiCheatAlert: FC = () => {
  const { role } = useUserRole()
  const navigate = useNavigate()
  const isMonitor = RequireRole(Role.Monitor, role)

  const [pending, setPending] = useState(0)
  const [quarantinedCount, setQuarantinedCount] = useState(0)
  const [latestGameId, setLatestGameId] = useState<number | null>(null)

  const loadSummary = useCallback(async () => {
    if (!isMonitor) return
    try {
      const resp = await fetch('/api/admin/anticheat/summary', { credentials: 'same-origin' })
      if (!resp.ok) return
      const data = (await resp.json()) as SummaryResp
      setPending(data.pending ?? 0)
      setQuarantinedCount(data.quarantinedCount ?? 0)
      if (data.recent?.length > 0) setLatestGameId(data.recent[0].gameId)
    } catch {
      // ignored
    }
  }, [isMonitor])

  useEffect(() => {
    loadSummary()
    if (!isMonitor) return
    const onChanged = () => {
      loadSummary()
    }
    window.addEventListener('ac:alerts-changed', onChanged)
    const timer = window.setInterval(loadSummary, 20000)
    return () => {
      window.removeEventListener('ac:alerts-changed', onChanged)
      window.clearInterval(timer)
    }
  }, [loadSummary, isMonitor])

  useEffect(() => {
    if (!isMonitor) return

    const connection = new signalR.HubConnectionBuilder()
      .withUrl('/hub/monitor')
      .withHubProtocol(new signalR.JsonHubProtocol())
      .withAutomaticReconnect()
      .configureLogging(signalR.LogLevel.None)
      .build()

    connection.on('ReceivedAntiCheatAlert', (alert: AlertPush) => {
      setPending((prev) => prev + 1)
      if (alert.quarantined) setQuarantinedCount((prev) => prev + 1)
      setLatestGameId(alert.gameId)
      window.dispatchEvent(new CustomEvent('ac:alert-raised', { detail: alert }))

      showNotification({
        id: `ac-global-${alert.id}`,
        color: alert.level === 'red' ? 'red' : 'orange',
        title: `反作弊实时告警 [${alert.rule}]${alert.quarantined ? ' · 已自动隔离' : ''}`,
        message: (
          <Stack gap={4}>
            <Text size="xs">{alert.title}</Text>
            <Text
              size="xs"
              c="blue"
              fw={600}
              style={{ cursor: 'pointer' }}
              onClick={() => navigate(`/games/${alert.gameId}/monitor/anticheat`)}
            >
              点击立即前往反作弊监控处置 →
            </Text>
          </Stack>
        ),
        icon: <Icon path={mdiShieldAlertOutline} size={1} />,
        autoClose: alert.level === 'red' ? false : 8000,
        withCloseButton: true,
      })
    })

    connection.start().catch(() => {
      // ignored
    })

    return () => {
      connection.stop().catch(() => {
        // ignored
      })
    }
  }, [isMonitor, navigate])

  if (!isMonitor || pending <= 0) return null

  return (
    <Affix position={{ top: 14, right: 18 }} zIndex={300}>
      <Tooltip label={`当前有 ${pending} 条待处理反作弊告警${quarantinedCount > 0 ? `（${quarantinedCount} 队隔离中）` : ''}，点击处理`}>
        <Paper
          withBorder
          shadow="md"
          radius="xl"
          px="sm"
          py={6}
          style={{ cursor: 'pointer', borderColor: 'var(--mantine-color-red-filled)' }}
          onClick={() => {
            if (latestGameId) navigate(`/games/${latestGameId}/monitor/anticheat`)
            else navigate('/admin/games')
          }}
        >
          <Group gap={8} wrap="nowrap">
            <Indicator color="red" processing size={8}>
              <ActionIcon variant="light" color="red" size="sm" radius="xl">
                <Icon path={mdiShieldAlertOutline} size={0.85} />
              </ActionIcon>
            </Indicator>
            <Text size="xs" fw={700} c="red">
              反作弊告警
            </Text>
            <Badge size="sm" color="red" variant="filled">
              {pending}
            </Badge>
            {quarantinedCount > 0 && (
              <Badge size="xs" color="orange" variant="light">
                隔离 {quarantinedCount}
              </Badge>
            )}
          </Group>
        </Paper>
      </Tooltip>
    </Affix>
  )
}
