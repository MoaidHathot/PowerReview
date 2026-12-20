local function wait(predicate)
  assert(vim.wait(3000, predicate, 5), "transport timed out")
end

return {
  {
    name = "Session pickers render only after async results arrive",
    fn = function()
      local store = require("power-review.store")
      local old = store.list_async
      for _, name in ipairs({ "fzf_lua", "telescope" }) do
        local picker = require("power-review." .. name)
        local render, pending, shown = picker._show_sessions
        store.list_async = function(cb)
          pending = cb
        end
        picker._show_sessions = function(opts, items)
          shown = opts.test and items[1].id
        end
        picker.sessions({ test = true })
        assert(pending and not shown)
        pending({ { id = "correct" } })
        picker._show_sessions = render
        assert(shown == "correct")
      end
      store.list_async = old
    end,
  },
  {
    name = "RPC decodes partial lines, closes idle processes and never replays a disconnected write",
    fn = function()
      local rpc = require("power-review.rpc")
      rpc.stop()
      local system = vim.system
      local jobs, replies = {}, {}
      vim.system = function(_, opts, exit)
        local job = { stdout = opts.stdout, exit = exit, sent = {} }
        function job:write(data)
          if data then
            table.insert(self.sent, vim.json.decode(data))
          else
            self.closed = true
          end
        end
        table.insert(jobs, job)
        return job
      end
      local function request(args)
        rpc.request({ "fixture" }, args, nil, 1000, function(result)
          table.insert(replies, result)
        end, { idle_ms = 30, structured = true }, vim.fn.getcwd())
      end
      local ok, err = pcall(function()
        request({ "comment", "create" })
        jobs[1].exit({ code = 1 })
        wait(function()
          return #replies == 1
        end)
        assert(replies[1].code ~= 0 and #jobs == 1)
        request({ "status" })
        request({ "session" })
        local current = jobs[2]
        assert(#current.sent == 2 and current.sent[1].params.args[1] == "status")
        local function line(i)
          return vim.json.encode({ id = current.sent[i].id, result = { code = 0, data = { value = i } } }) .. "\n"
        end
        local stream = line(2) .. line(1)
        current.stdout(nil, stream:sub(1, 5))
        current.stdout(nil, stream:sub(6))
        wait(function()
          return current.closed
        end)
        assert(#replies == 3 and replies[2].data.value == 2 and replies[3].data.value == 1)
        request({ "status" })
        assert(#jobs == 3 and #jobs[3].sent == 1)
        jobs[3].exit({ code = 0 })
        wait(function()
          return #replies == 4
        end)
      end)
      rpc.stop()
      vim.system = system
      assert(ok, err)
    end,
  },
  {
    name = "Inbox shows cached rows first and keeps the selection across a background reorder",
    fn = function()
      local cli = require("power-review.cli")
      local original, calls = cli.run_async, {}
      cli.run_async = function(cmd, done)
        table.insert(calls, { cmd = cmd, done = done })
      end
      local function item(id)
        return {
          id = id,
          url = tostring(id),
          project = "p",
          repository = "repo",
          title = "test" .. id,
          author = "a",
          state = "needs-review",
          reasons = { "assigned" },
        }
      end
      local ok, err = pcall(function()
        require("power-review.ui.workspace").inbox({ "inbox", "adaptive" })
        assert(#calls == 1 and vim.tbl_contains(calls[1].cmd, "cached"))
        calls[1].done(nil, { items = { item(1), item(2) } })
        assert(#calls == 2 and vim.tbl_contains(calls[2].cmd, "adaptive"))
        vim.api.nvim_win_set_cursor(0, { 3, 0 })
        assert(vim.api.nvim_get_current_line():find("test1"))
        calls[2].done(nil, { items = { item(2), item(1) } })
        assert(vim.api.nvim_win_get_cursor(0)[1] == 4 and vim.api.nvim_get_current_line():find("test1"))
        vim.cmd("close")
      end)
      cli.run_async = original
      assert(ok, err)
    end,
  },
}
