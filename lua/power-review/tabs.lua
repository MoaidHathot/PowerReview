-- Review tabs own UI state. A native diff tab points back to the owning review.
local M = {}
local tabs = {}

function M.current(tab)
  tab = tab or vim.api.nvim_get_current_tabpage()
  if not tabs[tab] then
    tabs[tab] = { panels = {}, queue = {}, owner = tab }
  end
  return tabs[tab]
end

function M.link(tab, state)
  tabs[tab] = state
end

-- Keep existing panel methods shared while isolating their mutable fields.
function M.panel(name, defaults)
  local function fields()
    local panels = M.current().panels
    if not panels[name] then
      panels[name] = vim.deepcopy(defaults or {})
    end
    return panels[name]
  end
  return setmetatable({}, {
    __index = function(_, key)
      return fields()[key]
    end,
    __newindex = function(self, key, value)
      if key:sub(1, 1) == "_" and type(value) ~= "function" then
        fields()[key] = value
      else
        rawset(self, key, value)
      end
    end,
  })
end

-- Delayed UI callbacks must never mutate another review after a tab switch.
function M.bind(callback)
  local state = M.current()
  local id = state.session and state.session.id
  local workspace = state.workspace
  return function(err, result)
    local function deliver()
      if not state.disposed and workspace == state.workspace and id == (state.session and state.session.id) then
        callback(err, result)
      end
    end
    if M.current() == state then
      deliver()
    elseif not state.disposed then
      table.insert(state.queue, deliver)
    end
  end
end

function M.setup()
  local group = vim.api.nvim_create_augroup("PowerReviewTabs", { clear = true })
  vim.api.nvim_create_autocmd("TabEnter", {
    group = group,
    callback = function()
      local state = M.current()
      vim.schedule(function()
        if state ~= M.current() then
          return
        end
        local queue = state.queue
        state.queue = {}
        for _, fn in ipairs(queue) do
          fn()
        end
        if state.session then
          require("power-review.watcher").render(state)
        end
      end)
    end,
  })
  vim.api.nvim_create_autocmd({ "TabClosed", "VimLeavePre" }, {
    group = group,
    callback = function(event)
      local function collect()
        for tab, state in pairs(tabs) do
          if event.event == "VimLeavePre" or not vim.api.nvim_tabpage_is_valid(tab) then
            tabs[tab] = nil
            if not vim.tbl_contains(vim.tbl_values(tabs), state) then
              state.disposed = true
              require("power-review.watcher").stop(state)
            end
          end
        end
      end
      if event.event == "VimLeavePre" then
        collect()
      else
        vim.schedule(collect)
      end
    end,
  })
end

return M
