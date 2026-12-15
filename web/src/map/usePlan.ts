import { useEffect, useState } from 'react'
import { request } from '../bridge'
import type { Plan, Route } from '../model'
import { message } from '../text'

// 预览只接受执行端规划结果，不在前端连接跨障碍航点。
export function usePlan(route: Route | undefined, revision?: string) {
  const [result, setResult] = useState<{ route: Route; plan?: Plan; error?: string; revision?: string }>()
  const [attempt, retry] = useState(0)
  useEffect(() => {
    if (!route?.points.length) return
    let live = true
    const timer = setTimeout(() => {
      request('preview', { route }).then(plan => {
        if (live) setResult({ route, plan, revision })
      }, err => {
        if (live) setResult({ route, error: message(err), revision })
      })
    }, 150)
    return () => { live = false; clearTimeout(timer) }
  }, [route, attempt, revision])
  const current = route && result?.route === route && result.revision === revision ? result : undefined
  return {
    loading: !current && !!route?.points.length, plan: current?.plan, error: current?.error,
    replan: () => { setResult(undefined); retry(n => n + 1) },
  }
}
export type Preview = ReturnType<typeof usePlan>
