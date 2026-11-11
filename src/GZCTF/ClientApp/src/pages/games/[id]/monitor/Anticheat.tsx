import { FC } from 'react'
import { useParams } from 'react-router'
import { AnticheatPanel } from '@Components/admin/anticheat/AnticheatPanel'
import { WithGameMonitor } from '@Components/WithGameMonitor'

const MonitorAnticheat: FC = () => {
  const { id } = useParams()
  const numId = parseInt(id ?? '-1')

  return (
    <WithGameMonitor>
      <AnticheatPanel gameId={numId} mode="alerts" />
    </WithGameMonitor>
  )
}

export default MonitorAnticheat
