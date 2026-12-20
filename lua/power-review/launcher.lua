-- Probe at first use, never while loading the plugin. A pinned fallback avoids
-- dnx's cached, potentially much older unversioned package selection.
local M = { version = "0.28.0" }
local minimum_minor = tonumber(M.version:match("^0%.(%d+)"))
local resolved, waiting

local function select_command(path, result)
  local version = result and result.code == 0 and (result.stdout or ""):match("^%s*([^%s+]+)")
  local minor = version and version:match("^0%.(%d+)%.%d+$")
  if minor and tonumber(minor) >= minimum_minor then
    return { path }
  end
  return { "dnx", "--yes", "PowerReview@" .. M.version, "--" }
end

function M.reset()
  resolved, waiting = nil, nil
end

-- Explicit argv is literal, including a user-supplied dotnet project command.
function M.resolve(executable, callback)
  local function deliver(cmd)
    local copy = { unpack(cmd) }
    if callback then
      return callback(copy)
    end
    return copy
  end
  if executable ~= "auto" then
    return deliver(type(executable) == "table" and executable or { executable })
  end
  if resolved then
    return deliver(resolved)
  end
  if callback and waiting then
    table.insert(waiting, deliver)
    return
  end
  local path = vim.fn.exepath(vim.fn.has("win32") == 1 and "powerreview.exe" or "powerreview")
  if path == "" then
    resolved = select_command()
    return deliver(resolved)
  end
  local cmd, opts = { path, "--version" }, { text = true, timeout = 3000 }
  if not callback then
    local ok, result = pcall(function()
      return vim.system(cmd, opts):wait()
    end)
    resolved = select_command(path, ok and result)
    return deliver(resolved)
  end
  local queue = { deliver }
  waiting = queue
  local function done(result)
    local chosen = select_command(path, result)
    if waiting == queue then
      resolved, waiting = chosen, nil
    end
    for _, send in ipairs(queue) do
      send(chosen)
    end
  end
  local ok = pcall(vim.system, cmd, opts, vim.schedule_wrap(done))
  if not ok then
    done()
  end
end

return M
