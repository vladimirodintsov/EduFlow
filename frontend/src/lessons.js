export const statuses = ['Запланировано', 'На согласовании', 'Подтверждено', 'Проведено', 'Отменено']

export function localDay(date = new Date()) {
  return [date.getFullYear(), date.getMonth() + 1, date.getDate()].map(v => String(v).padStart(2, '0')).join('-')
}

export function money(rubles) {
  return rubles.toLocaleString('ru-RU', { minimumFractionDigits: Number.isInteger(rubles) ? 0 : 2, maximumFractionDigits: 2 }) + ' ₽'
}

export function summarize(lessons, now) {
  const daily = {}
  let earned = 0
  let expected = 0
  let count = 0
  for (const lesson of lessons) {
    const cents = Math.round(lesson.price * 100)
    if (lesson.status === 3) {
      earned += cents
      count++
      daily[lesson.date] = (daily[lesson.date] || 0) + cents
    } else if ([0, 2].includes(lesson.status) && new Date(lesson.date + 'T' + lesson.startTime) >= now) {
      expected += cents
    }
  }
  return { earned: earned / 100, count, average: count ? Math.round(earned / count) / 100 : 0,
    expected: expected / 100, daily }
}
