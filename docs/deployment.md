# Онлайн через Docker Compose и WSS

Конфигурация рассчитана на Linux, Docker Compose, выделенный Docker daemon для проверок и домен с DNS-записью на сервер. Для Caddy нужны доступные порты 80 и 443. В контейнер сервера передаётся сокет с правами управления выделенным daemon. Не используйте основной системный сокет или daemon, обслуживающий другие проекты. Сокет должен быть доступен на чтение и запись группе WORKER_GID.

Пример подготовки в Bash. Укажите свой домен и путь к сокету выделенного daemon.

```bash
export GAME_DOMAIN=game.example.org
export WORKER_SOCKET=/run/codebreaker/docker.sock
export WORKER_GID=$(stat -c '%g' "$WORKER_SOCKET")
docker --host "unix://$WORKER_SOCKET" build -t codebreaker-sandbox-worker:v4 .
docker compose config --quiet
docker compose up -d --build
docker compose logs -f server
```

Для проверки из исходников с .NET SDK выполните

```bash
DOCKER_HOST="unix://$WORKER_SOCKET" dotnet run --project CodeBreaker.LevelValidator -c Release -- --docker --load
```

Адрес клиента — `wss://game.example.org`. Caddy завершает TLS и передаёт WebSocket в ASP.NET Core. База хранится в томе game_data. Сервер пишет структурированные логи в stdout. Остановка без удаления томов — `docker compose down`. При изменении Worker пересоберите его образ на выделенном daemon.

## Доступ преподавателя

После обновления сервера один раз выполните в интерактивном терминале

```bash
docker compose exec server dotnet CodeBreaker.Server.dll --setup-teacher
```

Задайте логин и пароль. Передайте их преподавателю по защищённому каналу. Для смены пароля повторите команду. Перезапуск не требуется. В клиенте используйте `https://` и домен Caddy. Порт 8080 сервера должен оставаться доступным только внутри закрытой сети Compose. Параметр `TeacherBehindHttpsProxy` допускает заголовок X-Forwarded-Proto от прокси, поэтому не открывайте этот порт наружу.

При первом старте банк из образа копируется в /data/levels.json. Все последующие изменения, резервная копия и /data/teacher.json с хешем пароля остаются в томе game_data при пересборке. При миграции сохраните существующий банк и резервную копию тома. Если задаёте собственный LevelsPath, подключайте каталог с правом записи для пользователя app, включая создание временного файла и замену банка. Отключите SeedLevelBank, если заполнение из образа не требуется.
