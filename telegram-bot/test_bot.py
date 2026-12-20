import unittest
from unittest.mock import AsyncMock, patch

from aiogram import Bot
from aiogram.types import CallbackQuery, Message, Update

import main


class Offline(unittest.IsolatedAsyncioTestCase):
    async def test_private_only(self):
        dp = main.build_dispatcher()
        bot = Bot("123456:dummy")
        user = {"id": 7, "first_name": "Demo", "is_bot": False}
        message = {"message_id": 2, "date": 1700000000, "text": "/start inv_demo", "from": user}
        with patch.object(main.api_client, "post", AsyncMock(return_value={"text": "OK", "buttons": []})) as post, \
                patch.object(Message, "answer", AsyncMock()) as answer:
            for kind, chat in [("group", -1), ("private", 8), ("private", 7)]:
                message["chat"] = {"type": kind, "id": chat}
                await dp.feed_update(bot, Update(update_id=11, message=message))
            post.assert_awaited_once_with("update", {"chatId": 7, "fromId": 7, "updateId": 11, "action": "inv_demo"})
            answer.assert_awaited_once()
            post.reset_mock()
            message["from"] = {"id": bot.id, "first_name": "EduFlow", "is_bot": True}
            callback = {"id": "demo", "chat_instance": "x", "from": user, "data": "action", "message": message}
            with patch.object(CallbackQuery, "answer", AsyncMock()):
                await dp.feed_update(bot, Update(update_id=12, callback_query=callback))
            post.assert_awaited_once_with("update", {"chatId": 7, "fromId": 7, "updateId": 12, "action": "action"})
        await bot.session.close()
