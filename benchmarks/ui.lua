vim.opt.rtp:prepend(vim.env.PR_ROOT or vim.fn.getcwd())
vim.opt.rtp:prepend(assert(vim.env.POWERREVIEW_TEST_NUI, "Point POWERREVIEW_TEST_NUI at a nui.nvim checkout"))
local pr = require("power-review")
local cli = require("power-review.cli")
pr.setup({
  cli = { executable = vim.json.decode(vim.env.PR_TOOL), persistent = true, structured = vim.env.PR_STRUCTURED == "1" },
  watcher = { enabled = false },
  notifications = { enabled = false },
})
local function median(fn)
  local times = {}
  for i = -2, 15 do
    local start = vim.uv.hrtime()
    local elapsed = fn() or (vim.uv.hrtime() - start) / 1e6
    if i > 0 then
      times[i] = elapsed
    end
  end
  table.sort(times)
  return times[8]
end
local load = median(function()
  local elapsed, err, snapshot
  local start = vim.uv.hrtime()
  cli.get_session(vim.env.PR_URL, function(failure, data)
    elapsed, err, snapshot = (vim.uv.hrtime() - start) / 1e6, failure, data
  end)
  assert(vim.wait(30000, function()
    return elapsed ~= nil
  end, 2))
  assert(not err and #snapshot.files == 30, err)
  return elapsed
end)
local panel, status = require("power-review.ui.files_panel"), require("power-review.statusline")
local raw = {
  revision = 1,
  id = "fixture",
  pull_request = { id = 42, title = "Synthetic" },
  files = {},
  threads = { items = {}, unread = { reply_to_ai = {} } },
  draft_operations = {},
  review = { reviewed_files = {}, changed_since_review = {} },
}
for i = 1, 1000 do
  local path = ("src/Area%02d/file%05d.cs"):format(i % 10, i)
  raw.files[i] = { path = path, change_type = "Edit" }
  if i % 10 < 7 then
    table.insert(raw.review.reviewed_files, path)
  elseif i % 10 == 7 then
    table.insert(raw.review.changed_since_review, path)
  end
  if i % 2 == 0 then
    raw.draft_operations["d" .. i] = { operation_type = "Comment", file_path = path, line_start = 3 }
  end
  raw.threads.items[i] = { id = i, file_path = path, line_start = 3, comments = { { id = 1 } } }
  if i % 3 == 0 then
    table.insert(raw.threads.unread.reply_to_ai, { thread_id = i, comment_id = 1 })
  end
end
local snapshot = cli.adapt_session(raw)
pr._set_current_session(snapshot)
vim.b.power_review_path = snapshot.files[998].path
local redraw = median(function()
  for _ = 1, 200 do
    status.get()
  end
end)
panel.open(snapshot)
local render = median(function()
  panel.refresh(snapshot)
end)
local reindex = median(function()
  snapshot.revision = snapshot.revision + 1
  panel.refresh(snapshot)
end)
local rows = vim.api.nvim_buf_line_count(panel._split.bufnr)
panel.close()
print(
  ("Neovim median ms: session %.3f, status x200 %.3f, 1000-file refresh %.3f, with reindex %.3f; rows %d"):format(
    load,
    redraw,
    render,
    reindex,
    rows
  )
)
assert(rows == 11)
