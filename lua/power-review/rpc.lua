-- Optional long-lived client. Never replay mutations after disconnect.
local M = {}
local process, serial, pending = nil, 0, {}

local function finish(id, response)
  local callback = pending[id]
  pending[id] = nil
  if callback then
    callback(response)
  end
end

local function start(prefix)
  local buffer = ""
  local job
  table.insert(prefix, "serve")
  job = vim.system(
    prefix,
    {
      stdin = true,
      text = true,
      stdout = function(err, data)
        if err or not data then
          return
        end
        buffer = buffer .. data
        while true do
          local pos = buffer:find("\n", 1, true)
          if not pos then
            break
          end
          local line = buffer:sub(1, pos - 1)
          buffer = buffer:sub(pos + 1)
          vim.schedule(function()
            local ok, msg = pcall(vim.json.decode, line)
            if ok and msg.id then
              finish(msg.id, msg.result or { code = 1, stderr = msg.error.message })
            end
          end)
        end
      end,
    },
    vim.schedule_wrap(function()
      if process == job then
        process = nil
        for id in pairs(pending) do
          finish(id, { code = 1, stderr = "PowerReview service disconnected; check session before retrying" })
        end
      end
    end)
  )
  process = job
  vim.api.nvim_create_autocmd("VimLeavePre", {
    once = true,
    callback = function()
      if process == job then
        job:write(nil)
      end
    end,
  })
end

function M.request(prefix, args, stdin, timeout, callback)
  if not process then
    local ok, err = pcall(start, prefix)
    if not ok then
      callback({ code = 1, stderr = tostring(err) })
      return
    end
  end
  serial = serial + 1
  local id = serial
  pending[id] = callback
  local body = vim.json.encode({
    jsonrpc = "2.0",
    id = id,
    method = "execute",
    params = { args = args, stdin = stdin, timeout_ms = timeout },
  })
  local ok, err = pcall(process.write, process, body .. "\n")
  if not ok then
    finish(id, { code = 1, stderr = tostring(err) })
  end
  vim.defer_fn(function()
    finish(id, { code = 1, stderr = "PowerReview request timed out; verify the session before retrying" })
  end, timeout + 2000)
end

return M
