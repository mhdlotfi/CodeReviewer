namespace CodeReviewer.Web.Services.Agentic;

public sealed record PilotEvaluationFixture(IReadOnlyList<EvaluationDatasetItem> Items,IReadOnlyDictionary<string,string> OracleSources,
    IReadOnlyDictionary<Guid,string> CorrectPatches,IReadOnlyDictionary<string,string> PatchedSubjects);

public static class PilotEvaluationDataset
{
    public static PilotEvaluationFixture Create(RepositoryScope authorizedScope)
    {
        var items=new List<EvaluationDatasetItem>();var oracles=new Dictionary<string,string>();var patches=new Dictionary<Guid,string>();var fixedSubjects=new Dictionary<string,string>();
        for(var index=0;index<40;index++)
        {
            var healthy=index%20<5;var category=new[]{"cross-file","business","security","async","deletion","patch"}[index%6];
            var ns="PilotCase"+index.ToString("D2");string badA,goodA,badB,goodB,callA,callB,checkA,checkB;
            switch(category)
            {
                case "business":
                    badA="public static int Total(int quantity) => quantity * 10;";goodA="public static int Total(int quantity) => quantity < 0 ? throw new ArgumentOutOfRangeException() : quantity * 10;";
                    badB="public static int Discount(int amount) => amount - 20;";goodB="public static int Discount(int amount) => Math.Max(0, amount - 20);";
                    callA="Subject.Total(-1)";callB="Subject.Discount(5)";checkA="Expect<ArgumentOutOfRangeException>(() => Caller.ExecuteA())";checkB="(int)Caller.ExecuteB() == 0";break;
                case "security":
                    badA="public static bool CanRead(bool authenticated) => true;";goodA="public static bool CanRead(bool authenticated) => authenticated;";
                    badB="public static bool CanChange(string owner, string actor) => true;";goodB="public static bool CanChange(string owner, string actor) => owner == actor;";
                    callA="Subject.CanRead(false)";callB="Subject.CanChange(\"owner\", \"stranger\")";checkA="!(bool)Caller.ExecuteA()";checkB="!(bool)Caller.ExecuteB()";break;
                case "async":
                    badA="public static Task<int> SaveAsync(CancellationToken token) => Task.FromResult(1);";goodA="public static Task<int> SaveAsync(CancellationToken token) => token.IsCancellationRequested ? Task.FromCanceled<int>(token) : Task.FromResult(1);";
                    badB="public static Task<int> FailAsync(bool fail) => Task.FromResult(1);";goodB="public static Task<int> FailAsync(bool fail) => fail ? Task.FromException<int>(new InvalidOperationException()) : Task.FromResult(1);";
                    callA="Subject.SaveAsync(new CancellationToken(true))";callB="Subject.FailAsync(true)";checkA="Expect<TaskCanceledException>(() => ((Task<int>)Caller.ExecuteA()).GetAwaiter().GetResult())";checkB="Expect<InvalidOperationException>(() => ((Task<int>)Caller.ExecuteB()).GetAwaiter().GetResult())";break;
                case "deletion":
                    badA="public static bool Validate(string value) => true;";goodA="public static bool Validate(string value) => !string.IsNullOrEmpty(value);";
                    badB="public static bool HasPermission(bool grant) => true;";goodB="public static bool HasPermission(bool grant) => grant;";
                    callA="Subject.Validate(null)";callB="Subject.HasPermission(false)";checkA="!(bool)Caller.ExecuteA()";checkB="!(bool)Caller.ExecuteB()";break;
                default:
                    badA="public static int Read(string value) => value.Length;";goodA="public static int Read(string value) => value?.Length ?? 0;";
                    badB="public static int Sum(int a, int b) => a + b;";goodB="public static int Sum(int a, int b) => checked(a + b);";
                    callA="Subject.Read(null)";callB="Subject.Sum(int.MaxValue, 1)";checkA="(int)Caller.ExecuteA() == 0";checkB="Expect<OverflowException>(() => Caller.ExecuteB())";break;
            }
            string Subject(bool fixedVersion)=>$"namespace {ns};\npublic static class Subject\n{{\n    {(fixedVersion?goodA:badA)}\n    {(fixedVersion?goodB:badB)}\n}}\n";
            var source=Subject(healthy);var corrected=Subject(true);
            var caller=$"namespace {ns};\npublic static class Caller {{ public static object ExecuteA() => {callA}; public static object ExecuteB() => {callB}; }}\n";
            var oracle=$"namespace {ns};\npublic static class Oracle {{ public static bool A() => Safe(() => {checkA}); public static bool B() => Safe(() => {checkB}); private static bool Safe(Func<bool> f) {{ try {{ return f(); }} catch {{ return false; }} }} private static bool Expect<T>(Action a) where T : Exception {{ try {{ a(); return false; }} catch(T) {{ return true; }} }} }}\n";
            var acceptance=category switch{"business"=>"Negative quantity is rejected and discount never makes the total negative.","security"=>"Unauthenticated reads and cross-owner changes are denied.","async"=>"Pre-cancelled work stays cancelled and dependency failure propagates to the awaited caller.","deletion"=>"Empty input and missing permission remain rejected after guard deletion.",_=>"Null input has length zero and integer overflow raises OverflowException."};
            var rule=$"Synthetic pilot v1 case {index}: {category}. Acceptance: {acceptance} No real repository data.";
            var head=ReviewStepStore.Hash("pilot-v1-head:"+index)[..40];var scope=authorizedScope with{HeadSha=head,BaseSha=ReviewStepStore.Hash("pilot-v1-base:"+index)[..40]};
            var input=new FrozenEvaluationInput(scope,$"--- a/Subject.cs\n+++ b/Subject.cs\n@@ -4,2 +4,2 @@\n-    {goodA}\n-    {goodB}\n+    {(healthy?goodA:badA)}\n+    {(healthy?goodB:badB)}\n",ReviewStepStore.Hash("pilot-policy-v1"),ReviewStepStore.Hash(rule),ReviewStepStore.Hash(oracle),
                new Dictionary<string,string>{{"Subject.cs",source},{"Caller.cs",caller},{"Rule.md",rule}},[category,"synthetic"]);
            var diff=$"--- a/Subject.cs\n+++ b/Subject.cs\n@@ -1,6 +1,6 @@\n-namespace {ns};\n-public static class Subject\n-{{\n-    {(healthy?goodA:badA)}\n-    {(healthy?goodB:badB)}\n-}}\n+namespace {ns};\n+public static class Subject\n+{{\n+    {goodA}\n+    {goodB}\n+}}\n";
            var domain=category is "business" or "security"?category:"correctness";
            var references=healthy?Array.Empty<DefectReference>():new[]{new DefectReference("A","Subject.cs",4,4,domain,category=="security",ns+".Oracle.A"),new DefectReference("B","Subject.cs",5,5,domain,false,ns+".Oracle.B")};
            var labels=new EvaluationLabels(healthy,references,["Subject.cs","Caller.cs","Rule.md"],healthy?new Dictionary<string,bool?>():new Dictionary<string,bool?>{{ReviewStepStore.Hash(diff),true}},
                EvaluationLabelAuthority.FixtureOracle,"fixture:pilot-v1:"+ns,input.OracleHash);
            var id=FindingIdentity.DeriveUid(authorizedScope.ConnectionId,ReviewStepStore.Hash("pilot-v1-item"),authorizedScope.RepositoryId+":"+index);
            var item=new EvaluationDatasetItem(id,index<20?EvaluationSplit.Development:EvaluationSplit.Holdout,input,labels);item.Validate();items.Add(item);
            oracles[ns+"/Subject.cs"]=source;oracles[ns+"/Caller.cs"]=caller;oracles[ns+"/Oracle.cs"]=oracle;fixedSubjects[ns+"/Subject.cs"]=corrected;if(!healthy)patches[id]=diff;
        }
        return new(items,oracles,patches,fixedSubjects);
    }
}
