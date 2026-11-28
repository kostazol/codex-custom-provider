# CodexCustomProvider

Утилита для Windows, которая подключает пользовательский провайдер к Codex в ChatGPT Desktop. Она также может показывать личную квоту в Desktop и в трее Windows.

## Подключение

1. Установите ChatGPT Desktop и .NET Desktop Runtime 10 x64. Закройте ChatGPT Desktop перед сменой провайдера.
2. Запустите `CodexCustomProvider.exe`. Введите адрес сервера и API-ключ вашего провайдера.
3. Нажмите «Проверить подключение», затем «Установить провайдера». Откройте ChatGPT Desktop снова.

Провайдер должен поддерживать маршруты Codex `/backend-api/codex` и OpenAI-совместимый `/v1/models`. Для просмотра квоты нужен `/v1/usage`. Кнопка «Отключить провайдера» возвращает штатный OpenAI и сохраняет введённые настройки.

## Адрес по умолчанию

Чтобы заполнить поле адреса при первом запуске, откройте `connection.json` рядом с EXE и укажите свой сервер в `baseUrl`.

```json
{
  "baseUrl": "https://provider.example"
}
```

С пустым `baseUrl` адрес можно ввести в окне. Если провайдер уже настроен, в окне появится его сохранённый адрес. API-ключ вводится в приложении.

## Сборка

На Windows x64 с .NET SDK 10 выполните из корня репозитория.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-desktop.ps1
```

Готовые `CodexCustomProvider.exe` и `connection.json` появятся в `dist/codex-custom-provider-1.6.6-win-x64/`.
