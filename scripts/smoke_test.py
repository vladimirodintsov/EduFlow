#!/usr/bin/env python3
"""Локальный smoke-тест EduFlow.Api (без внешних зависимостей).

Сценарий: создание ученика -> инвайт -> привязка ТГ-чата -> заявка на слот
-> согласование -> напоминания -> правило отмен -> перенос (drag&drop) -> дайджест.

Запуск:  python3 scripts/smoke_test.py   (API должен быть запущен на API env)
"""
import json
import os
import sys
import urllib.request
from datetime import date, datetime, timedelta

API = os.environ.get("API", "http://localhost:5000")
ADMIN = {"X-Admin-Token": os.environ.get("ADMIN_TOKEN", "change-me-admin")}
BOT = {"X-Bot-Token": os.environ.get("BOT_TOKEN", "change-me-bot")}
CHAT_ID = 777001

passed, failed = 0, 0


def req(method, path, headers, data=None):
    body = json.dumps(data).encode() if data is not None else None
    r = urllib.request.Request(API + path, data=body, method=method,
                               headers={**headers, "Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(r) as resp:
            return resp.status, json.loads(resp.read().decode() or "null")
    except urllib.error.HTTPError as e:
        raw = e.read().decode()
        try:
            return e.code, json.loads(raw)
        except Exception:
            return e.code, {"raw": raw[:300]}


def check(name, cond, detail=""):
    global passed, failed
    if cond:
        passed += 1
        print(f"PASS  {name}")
    else:
        failed += 1
        print(f"FAIL  {name}  {detail}")


def expect(name, code, body, want):
    check(name, code == want, f"[got {code}] {json.dumps(body, ensure_ascii=False)[:200]}")
    return body if code == want else {}


today = date.today()
monday = today - timedelta(days=today.weekday())
next_sunday = monday + timedelta(days=13)
tomorrow = today + timedelta(days=1)
dow_tomorrow = tomorrow.weekday()          # 0=пн (как трактует API слотов)
lesson_tomorrow = datetime.now() + timedelta(minutes=90)   # завтра (UTC-сервер), через 1.5ч -> вне cutoff=2ч, внутри 24ч
soon = lesson_tomorrow.strftime("%H:%M")

print("== 1. Авторизация ==")
c, b = req("GET", "/api/students", {"X-Admin-Token": "wrong"})
expect("плохой admin-токен отклонён (401)", c, b, 401)
c, b = req("GET", "/api/bot/pending", {})
expect("бот без токена отклонён (401)", c, b, 401)

print("== 2. Ученики: CRUD ==")
c, b = req("POST", "/api/students", ADMIN,
           {"name": "Иван Петров", "contact": "@ivan_p", "lessonPrice": 1200})
b = expect("создание ученика", c, b, 200)
sid = b.get("id", "0" * 32)
c, b = req("GET", "/api/students", ADMIN)
lst = expect("список учеников", c, b, 200)
check("ученик виден в списке", any(s["id"] == sid for s in lst))
c, b = req("PUT", f"/api/students/{sid}", ADMIN,
           {"lessonPrice": 1500, "cancellationRuleEnabled": True, "cancelCutoffHours": 2})
b = expect("правка ученика (правило отмен, cutoff=2ч)", c, b, 200)
check("цена обновлена до 1500", b.get("lessonPrice") == 1500, str(b))

print("== 3. Инвайт-ссылка ==")
c, b = req("POST", f"/api/students/{sid}/invite", ADMIN)
b = expect("выпуск инвайта", c, b, 200)
code = b.get("code", "")
check("есть ссылка t.me для бота", "t.me/" in b.get("botStartLink", ""), str(b))

print("== 4. Бот: активация инвайта (привязка чата) ==")
c, b = req("POST", "/api/bot/resolve-invite", BOT, {"chatId": CHAT_ID, "code": code})
expect("resolve-invite привязывает чат", c, b, 200)
c, b = req("POST", "/api/bot/resolve-invite", BOT, {"chatId": CHAT_ID, "code": code})
expect("повторная активация инвайта отклонена", c, b, 400)
c, b = req("GET", "/api/students", ADMIN)
stu = next((s for s in b if s["id"] == sid), {})
check("isLinked=true после привязки", stu.get("isLinked") is True, str(stu))

print("== 5. Недельный шаблон: слот ==")
c, b = req("POST", "/api/slots", ADMIN,
           {"dayOfWeek": dow_tomorrow, "startTime": "16:00", "durationMinutes": 60, "isBlocked": False})
b = expect("добавление слота", c, b, 200)
tid = b.get("id", "0" * 32)

print("== 6. Ученик выбирает слот -> заявка Pending ==")
c, b = req("POST", "/api/bot/request-slot", BOT,
           {"templateId": tid, "chatId": CHAT_ID, "note": "удобно по вторникам"})
b = expect("request-slot создаёт заявку", c, b, 200)
rid = b.get("requestId", "")
c, b = req("GET", "/api/pending", ADMIN)
lst = expect("список заявок (админ)", c, b, 200)
check("заявка видна преподавателю", any(r["lessonId"] == rid for r in lst), str(lst))

print("== 7. Согласование заявки ==")
c, b = req("PUT", f"/api/pending/{rid}?approve=true", ADMIN)
b = expect("approve", c, b, 200)
check("статус стал Confirmed (2)", b.get("status") == 2, str(b))
c, b = req("PUT", f"/api/pending/{rid}?approve=true", ADMIN)
expect("повторное решение отклонено", c, b, 400)

print("== 8. Очередь напоминаний ==")
c, b = req("GET", "/api/bot/reminders", BOT)
rems = expect("reminders endpoint", c, b, 200)
mine = [r for r in rems if r["lessonId"] == rid]
if not mine:
    # Урок через ~1.5 часа — гарантированно попадает в 24-часовое окно напоминаний.
    c, b = req("POST", "/api/lessons", ADMIN,
               {"studentId": sid, "date": lesson_tomorrow.date().isoformat(), "startTime": soon,
                "durationMinutes": 60, "recurrence": 0})
    b = expect("создание урока в 24ч-окне из админки", c, b, 200)
    rid = b.get("id", rid)  # дальше проверяем напоминания и отмену на этом уроке
    c, b = req("GET", "/api/bot/reminders", BOT)
    rems = b
    mine = [r for r in rems if r["lessonId"] == rid]
check("напоминание за 24ч стоит в очереди для чата ученика",
      bool(mine) and mine[0]["hoursBefore"] == 24, str(mine))
rm = next((r for r in rems if r["lessonId"] == rid), None)
if rm:
    check("в напоминании правильный chat_id ученика", rm["chatId"] == CHAT_ID, str(rm))
    c, b = req("POST", f"/api/bot/reminder-sent?lessonId={rid}&hoursBefore=24", BOT)
    expect("ack напоминания (reminder-sent)", c, b, 200)
    c, b = req("GET", "/api/bot/reminders", BOT)
    check("после ack напоминание не дублируется", all(r["lessonId"] != rid for r in b))

print("== 9. Правило отмен ==")
# 9a. Урок меньше чем через час (< cutoff=2ч) -> отмена блокируется правилом.
soon2 = (datetime.now() + timedelta(minutes=45)).strftime("%H:%M")  # < cutoff=2ч -> отмена блокируется
d2 = (datetime.now() + timedelta(minutes=45)).date().isoformat()
c, b = req("POST", "/api/lessons", ADMIN,
           {"studentId": sid, "date": d2, "startTime": soon2,
            "durationMinutes": 30, "recurrence": 0})
b = expect("создание урока внутри 2ч-порога", c, b, 200)
near_id = b.get("id", "")
c, b = req("POST", "/api/bot/cancel-lesson", BOT,
           {"lessonId": near_id, "chatId": CHAT_ID, "reason": "слишком поздно"})
expect("правило отмен блокирует отмену позже cutoff (400)", c, b, 400)
check("текст ошибки содержит порог 2 ч", "2 ч" in str(b.get("error", "")), str(b))

# 9b. Урок через ~1.5ч (> cutoff) -> отмена разрешена.
c, b = req("POST", "/api/bot/cancel-lesson", BOT,
           {"lessonId": rid, "chatId": CHAT_ID, "reason": "заболел"})
b = expect("отмена вне порога разрешена", c, b, 200)
check("статус стал Cancelled (4)", b.get("status") == 4, str(b))
check("зафиксирован инициатор student", b.get("cancelledBy") == "student", str(b))

c, b = req("POST", "/api/bot/cancel-lesson", BOT,
           {"lessonId": rid, "chatId": 999999, "reason": "hack"})
expect("чужой чат не может отменить урок", c, b, 400)

print("== 10. Drag&Drop-перенос + конфликты ==")
c, b = req("POST", "/api/lessons", ADMIN,
           {"studentId": sid, "date": tomorrow.isoformat(), "startTime": "19:00",
            "durationMinutes": 60, "recurrence": 0})
b = expect("создание переносимого урока", c, b, 200)
lid = b.get("id", "0" * 32)
c, b = req("PUT", f"/api/lessons/{lid}", ADMIN,
           {"date": next_sunday.isoformat(), "startTime": "11:00"})
b = expect("reschedule (drag&drop)", c, b, 200)
check("дата перенесена", b.get("date") == next_sunday.isoformat(), str(b))
c, b = req("POST", "/api/lessons", ADMIN,
           {"studentId": sid, "date": next_sunday.isoformat(), "startTime": "11:30",
            "durationMinutes": 60, "recurrence": 0})
expect("конфликт по времени отклонён", c, b, 400)

print("== 11. Завершение, дайджест, недельная сетка ==")
c, b = req("PUT", f"/api/lessons/{lid}/complete", ADMIN)
b = expect("отметка 'проведено'", c, b, 200)
check("статус Completed (3)", b.get("status") == 3, str(b))
c, b = req("POST", "/api/bot/link-tutor?chatId=111", BOT)
expect("привязка чата преподавателя", c, b, 200)
c, b = req("GET", "/api/bot/digest", BOT)
b = expect("дайджест дня для преподавателя", c, b, 200)
check("tutorChatId в дайджесте", b.get("tutorChatId") == 111, str(b)[:120])
c, b = req("GET", f"/api/bot/my-lessons?chatId={CHAT_ID}", BOT)
expect("my-lessons ученика", c, b, 200)
check("у ученика есть предстоящие уроки", len(b) >= 1, str(b)[:200])
c, b = req("GET", f"/api/lessons?from={monday.isoformat()}&to={next_sunday.isoformat()}", ADMIN)
week = expect("недельная сетка (admin)", c, b, 200)
check("в сетке есть уроки обеих недель", len(week) >= 3, f"count={len(week)}")
c, b = req("GET", "/api/settings", ADMIN)
expect("settings", c, b, 200)

print("== 12. Еженедельные занятия (Weekly) ==")
c, b = req("POST", "/api/lessons", ADMIN,
           {"studentId": sid, "date": (monday + timedelta(days=7)).isoformat(), "startTime": "17:00",
            "durationMinutes": 45, "recurrence": 1, "repeatUntil": (monday + timedelta(days=35)).isoformat()})
b = expect("создание weekly-цепочки", c, b, 200)
wid = b.get("id", "")
c, b = req("GET", f"/api/lessons?from={monday.isoformat()}&to={(monday + timedelta(days=40)).isoformat()}", ADMIN)
weekly = [l for l in b if l["studentName"] == "Иван Петров" and l["startTime"] == "17:00"]
check("генерация расписания: >=4 недельных урока", len(weekly) >= 4, f"count={len(weekly)}")

before = {l["id"]: l["status"] for l in b if l["studentId"] == sid}
print("== 13. Архивирование ==")
c, b = req("DELETE", f"/api/students/{sid}", ADMIN)
expect("архивирование ученика", c, b, 200)
c, b = req("DELETE", f"/api/slots/{tid}", ADMIN)
expect("архивирование слота", c, b, 200)
c, b = req("GET", f"/api/lessons?from={monday.isoformat()}&to={(monday + timedelta(days=40)).isoformat()}", ADMIN)
# A3 сохраняет историю, из активного расписания уходят только открытые записи.
after = {l["id"]: l["status"] for l in b if l["studentId"] == sid}
check("история сохранена, будущие занятия отменены",
      c == 200 and lid in before and wid in before and
      after == {key: status if status in (3, 4) else 4 for key, status in before.items()}, str(after))
c, b = req("GET", "/api/students", ADMIN)
check("архивный ученик скрыт", c == 200 and all(s["id"] != sid for s in b))
c, b = req("GET", "/api/slots", ADMIN)
check("архивный шаблон скрыт", c == 200 and all(s["id"] != tid for s in b))
c, b = req("GET", f"/api/bot/my-lessons?chatId={CHAT_ID}", BOT)
check("бот не показывает занятия архивного ученика", c == 200 and b == [])

print(f"\nRESULT: PASS={passed} FAIL={failed}")
sys.exit(0 if failed == 0 else 1)
