if not pcall(require, "nui.tree") then
  return {}
end

return {
  {
    name = "Files preserves selection and expansion; Sessions targets the new row after a reorder",
    fn = function()
      local files = require("power-review.ui.files_panel")
      local sessions = require("power-review.ui.sessions")
      local store = require("power-review.store")
      local snapshot = { pr_id = 1, pr_title = "Test", files = { { path = "dir/a.lua", change_type = "edit" } } }
      files.open(snapshot)
      local node = files._tree:get_node(2)
      node:expand()
      files._tree:render()
      vim.api.nvim_win_set_cursor(files._split.winid, { 3, 0 })
      table.insert(snapshot.files, 1, { path = "new", change_type = "add" })
      snapshot.revision = 2
      for _ = 1, 12 do
        files.refresh(snapshot)
      end
      assert(vim.api.nvim_buf_line_count(files._split.bufnr) == 4)
      assert(files._tree:get_node().file_path == "dir/a.lua")
      files.close()

      local old_list, old_resume = store.list_async, sessions._resume_session
      local rows, selected = {}, nil
      for i = 1, 10 do
        rows[i] = {
          id = "s" .. i,
          pr_id = i,
          provider_type = "azdo",
          org = "org",
          project = "p",
          repo = "repo",
          pr_title = "Title",
          draft_count = 0,
        }
      end
      store.list_async = function(callback)
        callback(rows)
      end
      sessions._resume_session = function(id)
        selected = id
      end
      sessions.open()
      vim.api.nvim_win_set_cursor(sessions._split.winid, { 2, 0 })
      rows[1], rows[4] = rows[4], rows[1]
      for _ = 1, 12 do
        sessions.refresh()
      end
      local win = sessions._split.winid
      assert(vim.api.nvim_buf_line_count(sessions._split.bufnr) == 11)
      assert(vim.api.nvim_win_get_cursor(win)[1] == 5)
      vim.api.nvim_win_call(win, function()
        vim.fn.maparg("o", "n", false, true).callback()
      end)
      sessions.close()
      store.list_async, sessions._resume_session = old_list, old_resume
      assert(selected == "s1")
    end,
  },
}
