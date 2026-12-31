On a Mac. On Linux the paths begin with `/home/you` in place of `/Users/you`:

```json
{
  "mcpServers": {
    "{{command}}": {
      "command": "/Users/you/.dotnet/tools/{{command}}",
      "args": [{{toolArgs}}, "--projects", "/Users/you/Games"]
    }
  }
}
```

On Windows, where nobody has tried it yet:

```json
{
  "mcpServers": {
    "{{command}}": {
      "command": "C:\\Users\\you\\.dotnet\\tools\\{{command}}.exe",
      "args": [{{toolArgs}}, "--projects", "C:\\Users\\you\\Games"]
    }
  }
}
```
