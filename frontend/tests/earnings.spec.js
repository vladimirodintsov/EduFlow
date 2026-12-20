import { test, expect } from '@playwright/test'
import { summarize } from '../src/lessons'

test('Сумма и средняя стоимость учитывают только проведённые занятия', () => {
  const date = '2026-01-02'
  const now = new Date(date + 'T12:00')
  const lesson = (status, price, startTime = '13:00') => ({ date, status, price, startTime })
  expect(summarize([
    lesson(3, 100.01, '09:00'), lesson(3, 100.02, '10:00'),
    lesson(4, 300), lesson(1, 400), lesson(0, 500), lesson(2, 0.1),
    lesson(2, 600, '11:00'),
  ], now)).toEqual({
    earned: 200.03, average: 100.02, expected: 500.1, count: 2, daily: { [date]: 20003 },
  })
})

test('Месяц без занятий', () => {
  expect(summarize([], new Date())).toEqual({ earned: 0, average: 0, expected: 0, count: 0, daily: {} })
})
