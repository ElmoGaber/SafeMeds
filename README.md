# SafeMeds-main-main

## ASP.NET Core WebSocket interface

The `SafeMeds.Web` app serves an Arabic chat interface and a `/ws` WebSocket
endpoint. It forwards chat messages to the existing FastAPI service at
`http://127.0.0.1:8000/`.

1. Start the FastAPI service from the repository root:

   ```bash
   uvicorn api_main:app --reload
   ```

2. In a separate terminal, start the web app:

   ```bash
   dotnet run --project SafeMeds.Web
   ```

3. Open the local URL printed by `dotnet run`.

Set `SafeMedsApiUrl` to change the FastAPI base URL, for example:

```bash
SafeMedsApiUrl=http://127.0.0.1:8000/ dotnet run --project SafeMeds.Web
```

