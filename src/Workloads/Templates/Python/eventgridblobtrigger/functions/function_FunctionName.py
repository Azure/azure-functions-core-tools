import logging

import azure.functions as func

# In projects without blueprint discovery, import and register bp in function_app.py.
bp = func.Blueprint()


@bp.function_name(name="function_FunctionName")
@bp.blob_trigger(arg_name="blob", path="PathValue/{name}", source="EventGrid", connection="ConnectionValue")
def main(blob: func.InputStream) -> None:
    logging.info("Processed blob %s (%s bytes).", blob.name, blob.length)
