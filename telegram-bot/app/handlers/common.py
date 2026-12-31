from app.handlers.start import private
from aiogram import Router
from aiogram.types import Message

router = Router(name="common")


@router.message()
async def echo_fallback(message: Message):
    if message.from_user and not message.from_user.is_bot:
        return private(message, message.from_user.id, "unknown")
