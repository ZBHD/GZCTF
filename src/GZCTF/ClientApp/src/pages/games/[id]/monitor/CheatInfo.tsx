import { FC, useEffect } from 'react'
import { useNavigate, useParams } from 'react-router'

// 原平台「作弊信息」页已屏蔽：统一由反作弊模块（/monitor/anticheat）接管，
// 旧书签直接重定向过去，不再渲染原页面。
const MonitorCheatInfo: FC = () => {
  const { id } = useParams()
  const navigate = useNavigate()

  useEffect(() => {
    navigate(`/games/${id}/monitor/anticheat`, { replace: true })
  }, [id])

  return null
}

export default MonitorCheatInfo
