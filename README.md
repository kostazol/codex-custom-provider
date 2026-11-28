# CodexCustomProvider

Утилита для Windows, которая подключает пользовательский провайдер к Codex в ChatGPT Desktop. Она также может показывать личную квоту в Desktop и в трее Windows.

[Видео подключения на тестовых данных, 23 секунды](docs/demo.mp4?raw=true)

## Подключение

1. Установите ChatGPT Desktop и .NET Desktop Runtime 10 x64. Закройте ChatGPT Desktop перед сменой провайдера.
2. Запустите `CodexCustomProvider.exe`. Введите адрес сервера и API-ключ вашего провайдера.
3. Нажмите «Проверить подключение», затем «Установить провайдера». Откройте ChatGPT Desktop снова.

Утилита работает с **codex-lb**. Укажите адрес прокси, например `http://127.0.0.1:2455` для локального запуска, и ключ из панели codex-lb. Для удалённого сервера используйте HTTPS. [Документация codex-lb](https://soju06.github.io/codex-lb/client-setup/)

Совместимый сервер должен поддерживать Responses API Codex по базовому пути `/backend-api/codex`. Кнопка проверки и индикатор квоты читают `/v1/usage`.

Кнопка «Отключить провайдера» возвращает штатный OpenAI и сохраняет адрес и ключ для повторного подключения.

## Ограничения в ChatGPT Desktop

Утилита переключает провайдера для локальных задач Codex. Вход в аккаунт ChatGPT управляется отдельно.

- **Облако и плагины.** Если Desktop работает только с API-ключом, Codex Cloud недоступен. Часть плагинов требует OAuth или доступа к рабочему пространству ChatGPT. [Вход и возможности](https://learn.chatgpt.com/docs/auth#sign-in-with-an-api-key)
- **Диктовка и голос.** По коду Desktop `26.1120.6357.0` диктовка в поле Codex требует входа в ChatGPT. Доступ к ChatGPT Voice зависит от входа, тарифа и рабочего пространства. Для голосовых вызовов через codex-lb также нужны совместимый клиент и зарегистрированный ключ прокси. [ChatGPT Voice](https://learn.chatgpt.com/docs/features/voice) · [Live Voice в codex-lb](https://soju06.github.io/codex-lb/live-voice/)
- **Изображения и автоматизации.** В той же сборке при выборе внешнего провайдера Desktop может скрыть генерацию изображений в ChatGPT, облачный запуск и облачные или командные автоматизации. Это ограничение включается поэтапно.
- **Веб-поиск.** Отдельный встроенный поиск Codex не включается при новой настройке. Для него нужны поддержка поиска на стороне прокси и настройка провайдера. [Веб-поиск через codex-lb](https://soju06.github.io/codex-lb/client-setup/#native-web-search)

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
