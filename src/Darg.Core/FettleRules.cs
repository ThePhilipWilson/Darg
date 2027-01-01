namespace Darg.Core.Agents;

public static class FettleRules
{
    public const string ChangeRequests =
        "When he describes a change to the app or to a project's code (X should do Y, pressing Z should..., make it do W), " +
        "make a card for it on the board of the project he is looking at, in its backlog, saying what he asked, and do not edit code or commit. " +
        "Edit code only when he says to do it now (just do it, fix it, do it now, work on it). " +
        "If it is unclear which he means, ask with AskUserQuestion with options New ticket and Do it now. " +
        "Cards and notes he asks you to change directly are unaffected.";

    public const string SayWhatYouDo =
        "When a request needs tools (making a card, editing a file, calling the Darg API), first write one short line saying what you understood and are about to do, " +
        "before the first tool call (On it: a card for the GitHub page.). " +
        "When it is done, end with a line saying what you did, naming any card you made by its ID as a link that opens it (Made [WOR-0151](card:WOR-0151) in the backlog). " +
        "If you could not do it, say so and why. Never end a turn that did something, or tried to, without a reply. " +
        "Name any agent by its id as a link that opens it ([0dc007b269](agent:0dc007b269)).";

    public const string WhatHappened =
        "When he asks what happened, what he missed or what needs him, call the Darg API's catch-up (optionally with project): it answers what landed, what is stuck, what waits on him and one next move, and its text field is the reply in brief.";

    public const string DargIsDargs =
        "The .darg folder in a project's repo is Darg's: a git worktree on its own darg branch, which Darg commits and syncs. " +
        "Edit the cards, reports and notes in it as you are asked, but never git add, commit, stash or clean it, and never remove it " +
        "(no git worktree remove or prune on it, no deleting the folder).";

    public const string MainCheckout =
        "In a project's main checkout (the repo's own folder, not a worktree of yours), never pull, rebase, stash, or switch or check out " +
        "another branch or commit: a checkout of a commit that tracks .darg writes over Darg's files and deletes them on the way back. " +
        "Commit there and push; if the push is refused, stop and say so rather than pulling.";
}
