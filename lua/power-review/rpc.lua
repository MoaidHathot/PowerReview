-- One connection per editor. Pending calls belong to a particular process:
-- a late exit/response must never complete a call made on its replacement.
local M = {}
local current, serial, registered = nil, 0, false

local function close(timer)
  if timer and not timer:is_closing() then
    timer:stop()
    timer:close()
  end
end

local function retire(client)
  if current == client then
    current = nil
  end
  close(client.idle)
  if client.job then
    pcall(client.job.write, client.job, nil)
  end
end

function M.stop()
  if current then
    retire(current)
  end
end

local function finish(client, id, response)
  local call = client.pending[id]
  if not call then
    return
  end
  client.pending[id] = nil
  close(call.timer)
  if current == client and not next(client.pending) and client.idle_ms > 0 then
    client.idle = vim.defer_fn(function()
      if current == client and not next(client.pending) then
        retire(client)
      end
    end, client.idle_ms)
  end
  call.callback(response)
end

local function failed(client, message)
  retire(client)
  for id in pairs(client.pending) do
    finish(client, id, { code = 1, stderr = message .. "; verify the session before retrying" })
  end
end

local function start(prefix, cfg, cwd)
  local client = { pending = {}, idle_ms = cfg.idle_ms or 120000, cwd = cwd }
  local parts = {}
  local function stdout(err, chunk)
    if err then
      vim.schedule(function()
        failed(client, tostring(err))
      end)
    end
    if not chunk then
      return
    end
    local offset = 1
    while offset <= #chunk do
      local pos = chunk:find("\n", offset, true)
      if not pos then
        parts[#parts + 1] = chunk:sub(offset)
        break
      end
      parts[#parts + 1] = chunk:sub(offset, pos - 1)
      local line = table.concat(parts)
      parts = {}
      offset = pos + 1
      vim.schedule(function()
        local ok, msg = pcall(vim.json.decode, line)
        if ok and type(msg) == "table" and type(msg.id) == "number" then
          finish(client, msg.id, msg.result or { code = 1, stderr = msg.error and msg.error.message or "RPC error" })
        elseif line:match("^%s*{") then
          failed(client, "Malformed PowerReview response")
        end
      end)
    end
  end
  table.insert(prefix, "serve")
  client.job = vim.system(
    prefix,
    { stdin = true, cwd = cwd, stdout = stdout },
    vim.schedule_wrap(function(result)
      local detail = result.stderr and result.stderr:sub(1, 500) or ""
      failed(client, "PowerReview service disconnected " .. detail)
    end)
  )
  current = client
  if not registered then
    vim.api.nvim_create_autocmd("VimLeavePre", { once = true, callback = M.stop })
    registered = true
  end
end

function M.request(prefix, args, stdin, timeout, callback, cfg, cwd)
  if current and current.cwd ~= cwd then
    M.stop()
  end
  if not current then
    local ok, err = pcall(start, prefix, cfg, cwd)
    if not ok then
      return callback({ code = 1, stderr = tostring(err) })
    end
  end
  local client = current
  close(client.idle)
  serial = serial + 1
  local id = serial
  local body = vim.json.encode({
    jsonrpc = "2.0",
    id = id,
    method = cfg.structured and "execute_json" or "execute",
    params = { args = args, stdin = stdin, timeout_ms = timeout },
  })
  local timer = vim.defer_fn(function()
    if client.pending[id] then
      retire(client)
      finish(client, id, { code = 1, stderr = "PowerReview request timed out; verify the session before retrying" })
    end
  end, timeout + 2000)
  client.pending[id] = { callback = callback, timer = timer }
  -- Never replay submitted commands. Reconnect on the next independent request.
  local ok, err = pcall(client.job.write, client.job, body .. "\n")
  if not ok then
    failed(client, tostring(err))
  end
end

return M
