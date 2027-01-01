"""Fixtures and an offline Telegram transport for scripts/demo.sh only."""
import asyncio
import re
import sys
from datetime import date, timedelta
from getpass import getpass
from unittest.mock import AsyncMock, patch

import httpx
from aiogram import Bot
from aiogram.types import CallbackQuery, Message, Update


def seed(origin):
    if origin != "https://127.0.0.1:15175":
        raise ValueError("Expected the local demo server")
    for login, teacher, student in [("anna", "Анна Демо", "Вера Демо"),
                                    ("boris", "Борис Демо", "Илья Демо")]:
        with httpx.Client(base_url=origin + "/api/v1/", timeout=30, headers={"Origin": origin}) as client:
            def post(path, **data):
                token = client.get("auth/csrf").raise_for_status().json()["token"]
                return client.post(path, json=data, headers={"X-CSRF-Token": token}).raise_for_status()

            post("auth/login", email=login + "@example.test", password="synthetic smoke purple moon")
            post("workspaces/become-teacher", name=teacher)
            profile = client.get("me").raise_for_status().json()
            client.headers["X-Workspace-Version"] = str(profile["workspaceVersion"])
            selected = post("session/workspace", membershipId=profile["memberships"][0]["membershipId"])
            client.headers["X-Workspace-Version"] = str(selected.json()["workspaceVersion"])
            pupil = post("students", name=student, contact=login + "-student@example.test", lessonPrice=1500.25)
            yesterday = date.today() - timedelta(days=1)
            post("lessons", studentId=pupil.json()["id"], date=yesterday.isoformat(),
                 startTime="14:00", durationMinutes=60, recurrence=0)
            for offset in (2, 3):
                post("slots", dayOfWeek=(date.today().weekday() + offset) % 7,
                     startTime="16:00", durationMinutes=60, isBlocked=False)
            post("auth/logout")


async def identify():
    from app.config import settings
    async with Bot(settings.bot_token) as bot:
        me = await bot.get_me()
        if (await bot.get_webhook_info()).url:
            sys.exit("Webhook активен. Используйте отдельного тестового бота.")
        print(me.username)


async def offline():
    from app.api_client import api_client
    from app.dispatcher import build_dispatcher
    dp = build_dispatcher()
    bot = Bot("123456:dummy")
    user = {"id": 71001, "first_name": "Вера", "is_bot": False}
    message = {"message_id": 1, "date": 1700000000, "chat": {"id": user["id"], "type": "private"}}
    buttons = []
    event = 0
    print("Офлайн · Telegram не подключён. Enter — приглашение, /start — меню, q — выход.", flush=True)
    try:
        while True:
            choice = input("Действие > ").strip()
            if choice == "q":
                break
            event += 1
            if choice == "" or choice == "/start":
                command = "/start"
                if not choice:
                    link = getpass("Ссылка из карточки ученика (ввод скрыт) > ").strip()
                    match = re.fullmatch(r"https://t.me/eduflow_offline_bot\?start=(inv_[\w-]{43})", link)
                    if not match:
                        print("Нужна полная ссылка из этого офлайн-демо.")
                        continue
                    command += " " + match[1]
                update = Update(update_id=event, message={**message, "from": user, "text": command})
            elif choice.isdecimal() and 1 <= int(choice) <= len(buttons):
                sender = {"id": bot.id, "first_name": "EduFlow", "is_bot": True}
                update = Update(update_id=event, callback_query={
                    "id": str(event), "chat_instance": "demo", "from": user,
                    "message": {**message, "from": sender}, "data": buttons[int(choice)-1].callback_data})
            else:
                print("Введите номер кнопки, /start или q.")
                continue
            with patch.object(Message, "answer", AsyncMock()) as answer, patch.object(CallbackQuery, "answer", AsyncMock()):
                await dp.feed_update(bot, update)
                print(answer.call_args.args[0])
                keyboard = answer.call_args.kwargs.get("reply_markup")
                buttons = [b for row in keyboard.inline_keyboard for b in row] if keyboard else []
                for number, button in enumerate(buttons, 1):
                    print(number, button.text)
    finally:
        await api_client.client.aclose()
        await bot.session.close()


if __name__ == "__main__":
    if sys.argv[1] == "seed":
        seed(sys.argv[2])
    elif sys.argv[1] == "identify":
        asyncio.run(identify())
    elif sys.argv[1] == "offline":
        asyncio.run(offline())
