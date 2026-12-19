-- All revision selection, file lookup, renames and diff generation live in Core.
local tabs = require("power-review.tabs")
local config = require("power-review.config")
local cli = require("power-review.cli")
local M = tabs.panel("diff")

function M.setup_diff_highlights()
  local c = config.get().ui.colors
  for name, color in pairs({ Add = c.diff_added, Change = c.diff_changed, Delete = c.diff_deleted, Text = c.diff_text }) do
    vim.api.nvim_set_hl(0, "PowerReviewDiff" .. name, { default = true, bg = color })
  end
end

local function lines(side)
  if side.binary then
    return { "[Binary file]" }
  end
  local result = vim.split((side.text or ""):gsub("\r\n", "\n"), "\n", { plain = true })
  if #result > 1 and result[#result] == "" then
    table.remove(result)
  end
  return result
end

local function pane(win, session, data, side)
  local snapshot = data[side]
  local buf = vim.api.nvim_create_buf(false, true)
  vim.bo[buf].bufhidden = "wipe"
  vim.bo[buf].swapfile = false
  vim.b[buf].power_review_path = data.path
  vim.b[buf].power_review_side = side
  vim.b[buf].power_review_revision = snapshot.revision
  vim.b[buf].power_review_source = data.right.revision
  vim.b[buf].power_review_base_iteration = data.base_iteration
  vim.api.nvim_buf_set_name(
    buf,
    ("powerreview://%d/%s/%s/%s"):format(buf, side, snapshot.revision:sub(1, 8), snapshot.path)
  )
  vim.api.nvim_buf_set_lines(buf, 0, -1, false, lines(snapshot))
  vim.bo[buf].filetype = vim.filetype.match({ filename = snapshot.path }) or ""
  vim.bo[buf].modifiable = false
  vim.api.nvim_win_set_buf(win, buf)
  vim.api.nvim_win_call(win, function()
    vim.cmd("diffthis")
    vim.wo.foldlevel = 99
    vim.wo.wrap = false
    vim.wo.signcolumn = "yes"
    vim.wo.winhighlight =
      "DiffAdd:PowerReviewDiffAdd,DiffChange:PowerReviewDiffChange,DiffDelete:PowerReviewDiffDelete,DiffText:PowerReviewDiffText"
  end)
  vim.keymap.set("n", "q", M.close, { buffer = buf, silent = true, desc = "Close review diff" })
  if not snapshot.missing and not snapshot.binary then
    require("power-review.ui.signs").attach(buf, data.path, session)
  end
end

local function native(session, data)
  local state = tabs.current()
  local d = state.diff
  if
    not (
      config.get().ui.diff.reuse_tab
      and d
      and d.provider == "native"
      and vim.api.nvim_tabpage_is_valid(d.tabpage)
      and vim.api.nvim_win_is_valid(d.left)
      and vim.api.nvim_win_is_valid(d.right)
    )
  then
    vim.cmd("tabnew")
    local tab = vim.api.nvim_get_current_tabpage()
    tabs.link(tab, state)
    local left = vim.api.nvim_get_current_win()
    vim.cmd("rightbelow vnew")
    d = { tabpage = tab, left = left, right = vim.api.nvim_get_current_win(), provider = "native" }
    state.diff = d
  else
    vim.api.nvim_set_current_tabpage(d.tabpage)
  end
  d.file_path, d.session_id = data.path, session.id
  M.setup_diff_highlights()
  pane(d.left, session, data, "left")
  pane(d.right, session, data, "right")
  vim.api.nvim_set_current_win(data.right.missing and d.left or d.right)
  vim.cmd("diffupdate")
end

function M.has_codediff()
  return vim.fn.exists(":CodeDiff") == 2 or pcall(require, "codediff")
end

local function external(session, provider, file, left, right)
  local state = tabs.current()
  if not left or not right or session.local_review or not (session.worktree_path or session.repo_path) then
    return false
  end
  local ok = pcall(function()
    if provider == "codediff" and M.has_codediff() then
      if file then
        vim.cmd.edit(vim.fn.fnameescape((session.worktree_path or session.repo_path) .. "/" .. file))
        vim.cmd.CodeDiff({ args = { "file", left, right } })
      else
        vim.cmd.CodeDiff({ args = { left .. ".." .. right } })
      end
    elseif provider == "diffview" then
      local args = { left .. ".." .. right }
      if file then
        vim.list_extend(args, { "--", file })
      end
      vim.cmd.DiffviewOpen({ args = args })
    else
      error("No compatible external diff provider")
    end
  end)
  if not ok then
    return false
  end
  local tab = vim.api.nvim_get_current_tabpage()
  tabs.link(tab, state)
  state.diff = { tabpage = tab, provider = provider, file_path = file, session_id = session.id }
  vim.schedule(function()
    require("power-review.ui.signs")._attach_visible_diff_buffers()
  end)
  return true
end

function M.open_file(session, path, callback, opts)
  opts = opts or {}
  local state = tabs.current()
  local args = { "diff", "--pr-url", session.pr_url, "--file", path, "--format", "sides" }
  if opts.since then
    table.insert(args, "--since-review")
  end
  if opts.from then
    vim.list_extend(args, { "--from", tostring(opts.from) })
  end
  if opts.to then
    vim.list_extend(args, { "--to", tostring(opts.to) })
  end
  state.diff_request = (state.diff_request or 0) + 1
  local seq = state.diff_request
  cli.run_async(args, function(err, data)
    if seq ~= state.diff_request then
      return
    end
    if err then
      vim.notify("[PowerReview] " .. err, vim.log.levels.ERROR)
      if opts.since and callback then
        callback(err)
      end
      return
    end
    local provider = opts.provider or config.get().ui.diff.provider
    if provider == "native" or not external(session, provider, path, data.left.revision, data.right.revision) then
      native(state.session or session, data)
    end
    if callback then
      callback()
    end
  end)
  return true
end

function M.open_file_native(session, path, cb)
  return M.open_file(session, path, cb, { provider = "native" })
end
function M.open_file_codediff(session, path, cb)
  return M.open_file(session, path, cb, { provider = "codediff" })
end
function M.open_iteration_diff(session, path, _, _, cb)
  return M.open_file(session, path, cb, { since = true })
end

function M.open_explorer(session, cb)
  if not external(session, config.get().ui.diff.provider, nil, session.common_commit, session.source_commit) then
    require("power-review.ui.files_panel").open(session)
  end
  if cb then
    cb()
  end
  return true
end

function M.get_current()
  local d = tabs.current().diff
  if d and vim.api.nvim_tabpage_is_valid(d.tabpage) then
    return d
  end
end
function M.is_open()
  return M.get_current() ~= nil
end
function M.close()
  local state = tabs.current()
  local d = M.get_current()
  state.diff = nil
  if not d then
    return
  end
  if d.provider == "native" and #vim.api.nvim_list_tabpages() > 1 then
    vim.cmd(vim.api.nvim_tabpage_get_number(d.tabpage) .. "tabclose")
  elseif d.provider == "native" then
    vim.cmd("diffoff!")
    if vim.api.nvim_win_is_valid(d.left) then
      pcall(vim.api.nvim_win_close, d.left, false)
    end
    vim.cmd("enew")
  end
end

return M
