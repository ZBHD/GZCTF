import * as signalR from '@microsoft/signalr'
import { Alert, Badge, Button, Center, Group, Paper, Stack, Text, ThemeIcon, Title } from '@mantine/core'
import { showNotification } from '@mantine/notifications'
import { mdiAlertOutline, mdiRefresh, mdiShieldLockOutline } from '@mdi/js'
import { Icon } from '@mdi/react'
import dayjs from 'dayjs'
import React, { FC, useCallback, useEffect, useState } from 'react'
import { useLocation } from 'react-router'
import { RequireRole } from '@Components/WithRole'
import { useUserRole } from '@Hooks/useUser'
import { Role } from '@Api'

interface QuarantineStatus {
  quarantined: boolean
  alertId?: number | null
  rule?: string | null
  reason?: string | null
  triggeredAt?: string | null
  contactHint?: string
}

interface WarningPush {
  gameId: number
  rule: string
  title: string
  message: string
  timestamp: string
}

export const AntiCheatGuard: FC<React.PropsWithChildren<{ gameId: number }>> = ({ gameId, children }) => {
  const location = useLocation()
  const { role } = useUserRole()
  const [status, setStatus] = useState<QuarantineStatus>({ quarantined: false })
  const [checking, setChecking] = useState(false)

  // 管理员/监考访问监控页、或任意用户查看排行榜时不拦截
  const isExempt =
    (location.pathname.includes('/monitor') && RequireRole(Role.Monitor, role)) ||
    location.pathname.includes('/scoreboard')

  const fetchStatus = useCallback(async () => {
    if (!gameId || gameId <= 0 || isExempt) return
    setChecking(true)
    try {
      const resp = await fetch(`/api/game/${gameId}/AntiCheatStatus`, { credentials: 'same-origin' })
      if (!resp.ok) return
      const data = (await resp.json()) as QuarantineStatus
      setStatus(data)
    } catch {
      // ignored
    } finally {
      setChecking(false)
    }
  }, [gameId, isExempt])

  useEffect(() => {
    fetchStatus()
  }, [fetchStatus])

  useEffect(() => {
    if (!gameId || gameId <= 0) return

    const connection = new signalR.HubConnectionBuilder()
      .withUrl(`/hub/user?game=${gameId}`)
      .withHubProtocol(new signalR.JsonHubProtocol())
      .withAutomaticReconnect()
      .configureLogging(signalR.LogLevel.None)
      .build()

    connection.on('ReceivedAntiCheatQuarantine', (payload: QuarantineStatus) => {
      setStatus(payload)
      if (!payload.quarantined) {
        showNotification({
          color: 'teal',
          title: '风控核查已解除',
          message: '工作人员已放行您的队伍，现已恢复正常比赛操作。',
          autoClose: 6000,
        })
      }
    })

    connection.on('ReceivedAntiCheatWarning', (warning: WarningPush) => {
      showNotification({
        color: 'orange',
        title: warning.title || '反作弊系统提醒',
        message: warning.message,
        icon: <Icon path={mdiAlertOutline} size={1} />,
        autoClose: 10000,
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
  }, [gameId])

  if (!isExempt && status.quarantined) {
    return (
      <Center mih="calc(100vh - 220px)" py="xl">
        <Paper withBorder shadow="md" radius="lg" p="xl" maw={560} w="100%">
          <Stack align="center" gap="md" ta="center">
            <ThemeIcon size={72} radius="xl" variant="light" color="red">
              <Icon path={mdiShieldLockOutline} size={2.2} />
            </ThemeIcon>

            <Stack gap={4}>
              <Title order={3} c="red">
                已被反作弊系统检测，请等待工作人员处理
              </Title>
              <Text size="sm" c="dimmed">
                {status.contactHint ||
                  '您的队伍因触发反作弊风控机制，当前比赛操作已暂停，请等待工作人员核查处理。'}
              </Text>
            </Stack>

            <Group gap="xs" justify="center">
              {status.alertId && (
                <Badge size="lg" variant="light" color="red">
                  案件编号 #AC-{status.alertId}
                </Badge>
              )}
              {status.triggeredAt && (
                <Badge size="lg" variant="light" color="gray">
                  触发时间 {dayjs(status.triggeredAt).format('MM/DD HH:mm:ss')}
                </Badge>
              )}
            </Group>

            <Alert color="orange" variant="light" w="100%" ta="left" icon={<Icon path={mdiAlertOutline} size={1} />}>
              <Text size="xs">
                核查期间，查看题目、启动/续期容器与提交 Flag 均已暂停。如确认属于误报，工作人员放行后页面将自动恢复，无需重新登录。
              </Text>
            </Alert>

            <Button
              variant="light"
              color="red"
              loading={checking}
              leftSection={<Icon path={mdiRefresh} size={0.85} />}
              onClick={fetchStatus}
            >
              刷新核查状态
            </Button>
          </Stack>
        </Paper>
      </Center>
    )
  }

  return <>{children}</>
}
