namespace Hydronium.Emitters;

internal interface IEmitter<in TContext>
{
    string Emit(TContext context);
}