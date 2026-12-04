# Чистка репозитория

`.gitignore` уже исключает `mysql-data/`, `bin/`, `obj/`, `.vs/`. Если эти папки попали в коммиты раньше, уберите их из индекса (файлы на диске останутся):

```bash
git rm -r --cached mysql-data .vs
git rm -r --cached "**/bin" "**/obj"
git commit -m "Убрать данные MySQL и артефакты сборки из репозитория"
```

В `mysql-data` лежали закрытые ключи (`private_key.pem`, `ca-key.pem`, `server-key.pem`). Это ключи локальной dev-базы, но в истории Git их лучше не оставлять.
