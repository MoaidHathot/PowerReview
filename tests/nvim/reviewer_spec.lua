return {
  {
    name = "workbench grades a finding on the selected execution and preserves the prior discussion",
    fn = function()
      local tabs = require("power-review.tabs")
      local state = tabs.current()
      local saved, select = state.session, vim.ui.select
      local session = { pr_url = "local://review", workspace = "team", id = "a" }
      local data = {
        title = "Orders",
        metadata = { url = session.pr_url, workspace = session.workspace, iteration = "2" },
        status = {
          run = { reviewer = "team", id = "run-a" },
          progress = { completed_slices = 1, planned_slices = 1, agent_calls = 3, tool_calls = 2, elapsed_seconds = 9 },
        },
        report = {
          summary = "Reviewed",
          conclusion = "concerns",
          findings = { { id = "f1", state = "confirmed", concern = { title = "Expiry", severity = "high" } } },
          follow_ups = { { title = "Logic", outcome = "regressed", action = "reopen", thread = "thread:33" } },
          coverage = {},
          drafts = {},
        },
        ratings = {},
      }
      local function invoke(s, args, callback)
        assert(s == session and args[2] == "run-a")
        if args[1] == "rate" then
          assert(args[4] == "f1" and args[6] == "useful")
          data.ratings = { { finding = args[4], rating = args[6] } }
        end
        callback(data)
      end
      state.session = session
      vim.ui.select = function(items, _, cb)
        cb(items[2])
      end
      local ok, err = pcall(function()
        require("power-review.ui.reviewer").show(session, "run-a", invoke, function() end)
        local row = vim.fn.search("Expiry", "w")
        assert(row ~= 0)
        vim.fn.maparg("g", "n", false, true).callback()
        local text = table.concat(vim.api.nvim_buf_get_lines(0, 0, -1, false), " ")
        assert(text:find("useful") and text:find("thread:33") and text:find("reopen"))
        vim.cmd("close")
      end)
      vim.ui.select = select
      state.session = saved
      assert(ok, err)
    end,
  },
}
