import logging

import azure.functions as func

# In projects without blueprint discovery, import and register bp in function_app.py.
bp = func.Blueprint()


@bp.function_name(name="function_FunctionName")
@bp.queue_trigger(arg_name="message", queue_name="QueueNameValue", connection="ConnectionValue")
def main(message: func.QueueMessage) -> None:
    logging.info("Processed queue message %s: %s", message.id, message.get_body().decode("utf-8"))
