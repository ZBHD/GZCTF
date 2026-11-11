import { FC } from 'react'
import { useParams } from 'react-router'
import { AnticheatPanel } from '@Components/admin/anticheat/AnticheatPanel'

const GameAnticheatSettings: FC = () => {
  const { id } = useParams()
  const numId = parseInt(id ?? '-1')

  return <AnticheatPanel gameId={numId} mode="settings" />
}

export default GameAnticheatSettings
