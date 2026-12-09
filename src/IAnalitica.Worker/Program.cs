using IAnalitica.Worker;

// Worker (24 §8): procesa etl.Trabajo. Las cargas y la cartera corren con rol_etl; los reportes (y luego la IA) corren con rol_app y el
// contexto del solicitante (§4.2). Por eso el worker tiene DOS cadenas de conexión.
var builder = Host.CreateApplicationBuilder(args);
builder.AddWorker();
builder.Build().Run();
