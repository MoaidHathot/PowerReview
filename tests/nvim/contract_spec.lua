-- Exercise the real JSON contract, including atomic session replacements. No
-- network, configured client or user data is required.
local tests = {}
local dll = vim.env.POWERREVIEW_TEST_CLI
if not dll then
  return tests
end

local function wait(predicate, message)
  assert(vim.wait(12000, predicate, 20), message)
end

table.insert(tests, {
  name = "local Git via CLI and RPC, tab isolation, two watcher updates and left-side drafts",
  fn = function()
    local root = vim.fn.tempname()
    local repo = root .. "/repository"
    local orig = vim.fn.getcwd()
    local data, config = vim.env.XDG_DATA_HOME, vim.env.XDG_CONFIG_HOME
    vim.env.XDG_CONFIG_HOME = root
    vim.env.XDG_DATA_HOME = root
    vim.fn.mkdir(repo, "p")
    local function run(cmd)
      local result = vim.system(cmd, { cwd = repo, text = true }):wait()
      assert(result.code == 0, result.stderr)
      return result.stdout
    end
    local function git(...)
      run({ "git", ... })
    end
    local pr = require("power-review")
    local function test()
      git("init", "-b", "main")
      git("config", "user.email", "review@example.test")
      git("config", "user.name", "Reviewer")
      vim.fn.writefile({ "  original" }, repo .. "/space here.txt")
      git("add", ".")
      git("commit", "-m", "base")
      vim.fn.writefile({ "  staged" }, repo .. "/space here.txt")
      git("add", ".")
      vim.fn.writefile({ "  working" }, repo .. "/space here.txt")
      vim.cmd("tcd " .. vim.fn.fnameescape(repo))
      pr.setup({
        cli = { executable = { "dotnet", dll }, persistent = true },
        reviewer = vim.env.POWERREVIEW_TEST_REVIEWER
          and { executable = { "dotnet", vim.env.POWERREVIEW_TEST_REVIEWER } },
        remember_layout = false,
        notifications = { enabled = false },
        watcher = { debounce_ms = 20 },
      })
      vim.cmd("PowerReview local staged")
      wait(function()
        return pr.get_current_session() ~= nil
      end, "open timed out")
      local staged = pr.get_current_session()
      assert(staged.iteration_id == 1 and staged.files[1].change_type == "edit" and staged.pr_author ~= "")
      local owner = vim.api.nvim_get_current_tabpage()
      local function command(name, ...)
        return vim.json.decode(run({ "dotnet", dll, "comment", name, "--pr-url", staged.pr_url, ... }))
      end
      local comment = command(
        "create",
        "--file",
        "space here.txt",
        "--line-start",
        "1",
        "--side",
        "left",
        "--body",
        "test",
        "--severity",
        "high"
      )
      wait(function()
        return #pr.get_current_session().drafts == 1
      end, "first atomic change missed")
      command("approve", "--draft-id", comment.id)
      wait(function()
        return pr.get_current_session().drafts[1].status == "pending"
      end, "second atomic change missed")
      local actual = pr.get_current_session()
      assert(
        actual.files == staged.files and actual.threads == staged.threads,
        "draft-only patch reloaded entire snapshot"
      )
      assert(require("power-review.session_helpers").get_draft_counts(actual).pending == 1)
      local signs = require("power-review.ui.signs")
      assert(#signs.build_indicators(actual, "space here.txt", "left") == 1)
      assert(#signs.build_indicators(actual, "space here.txt", "right") == 0)
      local diff = require("power-review.ui.diff")
      diff.open_file(actual, "space here.txt")
      wait(function()
        return diff.is_open() and vim.b.power_review_path ~= nil
      end, "RPC diff did not open")
      assert(vim.api.nvim_get_current_line() == "  staged", "Diff incorrectly read working tree")
      assert(pr.get_current_session().id == staged.id)
      if vim.env.POWERREVIEW_TEST_REVIEWER then
        local diff_tab = vim.api.nvim_get_current_tabpage()
        local diff_buf = vim.api.nvim_get_current_buf()
        vim.cmd("PowerReview playground")
        wait(function()
          return vim.b.power_reviewer_playground ~= nil
        end, "reviewer did not pin and open a playground")
        local preview = vim.b.power_reviewer_playground
        local trial = vim.api.nvim_get_current_buf()
        assert(preview.file == "space here.txt" and preview.source == staged.source_commit)
        assert(vim.bo.modifiable and vim.api.nvim_get_current_line() == "  staged")
        vim.api.nvim_buf_set_lines(0, 0, -1, false, { "trial" })
        assert(require("power-review.reviewer").modified(staged))
        vim.cmd("write")
        assert(not require("power-review.reviewer").modified(staged))
        vim.cmd("new")
        vim.cmd.file("extra.cs")
        vim.api.nvim_buf_set_lines(0, 0, -1, false, { "second unsaved buffer" })
        assert(require("power-review.reviewer").modified(staged))
        assert(not require("power-review.reviewer").unsaved(staged.id, "other"))
        vim.cmd("bwipeout!")
        assert(vim.fn.readfile(repo .. "/space here.txt")[1] == "  working", "trial changed the checkout")
        assert(vim.api.nvim_buf_get_lines(diff_buf, 0, 1, false)[1] == "  staged", "trial changed pinned code")
        vim.cmd("tabclose")
        vim.api.nvim_set_current_tabpage(diff_tab)
        vim.api.nvim_buf_delete(trial, { force = true })
        vim.cmd("PowerReview workbench")
        wait(function()
          return vim.api.nvim_buf_get_name(0):find("PowerReviewer workbench", 1, true) ~= nil
        end, "reviewer workbench did not open")
        assert(table.concat(vim.api.nvim_buf_get_lines(0, 0, -1, false), " "):find("Coverage", 1, true))
        vim.cmd("close")
        vim.cmd("PowerReview artifacts")
        wait(function()
          return vim.api.nvim_buf_get_name(0):find("Artifacts", 1, true) ~= nil
        end, "review artifact list did not open")
        assert(table.concat(vim.api.nvim_buf_get_lines(0, 0, -1, false), " "):find("modified", 1, true))
        vim.cmd("close")
      end
      vim.cmd("PowerReview diagnostics")
      assert(#vim.diagnostic.get(vim.api.nvim_win_get_buf(diff.get_current().left)) == 1)
      diff.close()
      if pcall(require, "nui.tree") then
        local panel = require("power-review.ui.drafts")
        panel.open(actual)
        assert(panel.is_visible())
        panel.refresh(actual)
        panel.close()
      end
      vim.cmd("PowerReview dashboard")
      wait(function()
        return vim.api.nvim_buf_get_name(0):find("Dashboard", 1, true) ~= nil
      end, "dashboard did not render")
      vim.cmd("close")
      vim.cmd("PowerReview preview")
      wait(function()
        return vim.api.nvim_buf_get_name(0):find("Submit preview", 1, true) ~= nil
      end, "submission preview did not render")
      assert(table.concat(vim.api.nvim_buf_get_lines(0, 0, -1, false), "\n"):find("test", 1, true))
      vim.cmd("close")
      vim.cmd("PowerReview local working-tree")
      wait(function()
        return pr.get_current_session() and pr.get_current_session().id ~= staged.id
      end, "new session did not open")
      assert(#pr.get_current_session().drafts == 0)
      vim.api.nvim_set_current_tabpage(owner)
      assert(pr.get_current_session().id == staged.id, "lost owner session")
      run({ "dotnet", dll, "open", "--staged", "--workspace", "second" })
      vim.cmd("PowerReview workspace second")
      wait(function()
        local s = pr.get_current_session()
        return s and s.workspace == "second" and vim.bo.filetype == "power-review-cockpit"
      end, "workspace did not open")
      local second = vim.api.nvim_get_current_tabpage()
      assert(pr.get_current_session().id == staged.id and #pr.get_current_session().drafts == 0)
      vim.cmd("PowerReview discussions overlap default,second")
      local function rows()
        return vim.api.nvim_buf_get_lines(0, 0, -1, false)
      end
      wait(function()
        return table.concat(rows(), " "):find("read-only", 1, true)
      end, "no combined view")
      local found
      for i, text in ipairs(rows()) do
        if text:find("test", 1, true) and text:find("Pending", 1, true) then
          found = i
        end
      end
      assert(found, "no draft in combined view")
      vim.api.nvim_win_set_cursor(0, { found, 0 })
      vim.fn.maparg("<CR>", "n", false, true).callback()
      wait(function()
        return vim.api.nvim_buf_get_name(0):find("Discussion", 1, true)
      end, "no discussion details")
      vim.cmd("close")
      vim.cmd("close")
      vim.api.nvim_set_current_tabpage(owner)
      command("unapprove", "--draft-id", comment.id)
      wait(function()
        return pr.get_current_session().drafts[1].status == "draft"
      end, "default workspace watcher lost")
      vim.api.nvim_set_current_tabpage(second)
      assert(#pr.get_current_session().drafts == 0, "watcher leaked across workspaces")
      vim.api.nvim_set_current_tabpage(owner)
    end
    local ok, message = xpcall(test, debug.traceback)
    for _, tab in ipairs(vim.api.nvim_list_tabpages()) do
      require("power-review.watcher").stop(require("power-review.tabs").current(tab))
    end
    require("power-review.rpc").stop()
    vim.cmd("tcd " .. vim.fn.fnameescape(orig))
    vim.env.XDG_DATA_HOME, vim.env.XDG_CONFIG_HOME = data, config
    vim.fn.delete(root, "rf")
    assert(ok, message)
  end,
})
return tests
