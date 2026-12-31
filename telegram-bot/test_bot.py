import unittest
import asyncio
import httpx
from aiogram.exceptions import TelegramRetryAfter, TelegramForbiddenError, TelegramServerError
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
        with patch.object(Message, "answer", AsyncMock()) as answer:
            for kind, chat in [("group", -1), ("private", 8), ("private", 7)]:
                message["chat"] = {"type": kind, "id": chat}
                data = await dp.feed_update(bot, Update(update_id=11, message=message))
                self.assertEqual(data, {"chatId": 7, "fromId": 7, "action": "inv_demo"} if chat == 7 else None)
            answer.assert_not_awaited()
            message["from"] = {"id": bot.id, "first_name": "EduFlow", "is_bot": True}
            callback = {"id": "demo", "chat_instance": "x", "from": user, "data": "action", "message": message}
            with patch.object(CallbackQuery, "answer", AsyncMock()):
                data = await dp.feed_update(bot, Update(update_id=12, callback_query=callback))
            self.assertEqual(data, {"chatId": 7, "fromId": 7, "action": "action"})
        await bot.session.close()

    async def test_offset_stops_at_first_missing_ack(self):
        bot, dp = AsyncMock(), AsyncMock()
        dp.feed_update.return_value = {}
        bot.get_updates.side_effect = [[Update(update_id=i) for i in (11, 12, 13)], asyncio.CancelledError()]
        with patch.object(main.api_client, "post", AsyncMock(side_effect=[
                {"updateId": 11, "ack": "rejected"}, httpx.ReadTimeout("lost")])) as post, \
                patch.object(asyncio, "sleep", AsyncMock()):
            with self.assertRaises(asyncio.CancelledError):
                await main.poll(bot, dp)
            self.assertEqual(bot.get_updates.await_args.kwargs["offset"], 12)
            self.assertEqual(post.await_count, 2)

    async def test_retry_receipt_without_resend(self):
        task = dict(id="job", token="lease", buttons=[], chatId=7, text="demo")
        for error, result in [(None, "sent"), (TelegramRetryAfter(None, "limit", 42), "limited"),
                              (TelegramForbiddenError(None, "blocked"), "blocked"),
                              (TelegramServerError(None, "down"), "retry")]:
            bot = AsyncMock()
            bot.send_message.side_effect = error
            with patch.object(main.api_client, "post", AsyncMock(side_effect=[httpx.ReadTimeout("lost"), {}])) as post, \
                    patch.object(asyncio, "sleep", AsyncMock()):
                await main.deliver(bot, task)
                bot.send_message.assert_awaited_once()
                self.assertEqual(post.await_count, 2)
                self.assertEqual(post.await_args_list[0], post.await_args_list[1])
                receipt = post.await_args.args[1]
                self.assertEqual(receipt["result"], result)
                if result == "limited":
                    self.assertEqual(receipt["retryAfter"], 42)
