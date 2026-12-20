from aiogram import Router
from aiogram.types import Message

router = Router(name="common")


@router.message()
async def echo_fallback(message: Message) -> None:
    if message.chat.type == "private":
        await message.answer("Не понял команду. Напиши /start.")
