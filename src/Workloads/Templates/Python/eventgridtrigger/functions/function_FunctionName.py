import logging

import azure.functions as func

# In projects without blueprint discovery, import and register bp in function_app.py.
bp = func.Blueprint()


# Local endpoint: http://localhost:7071/runtime/webhooks/EventGrid?functionName=function_FunctionName
@bp.function_name(name="function_FunctionName")
@bp.event_grid_trigger(arg_name="event")
def main(event: func.EventGridEvent) -> None:
    logging.info("Received event %s for subject %s.", event.event_type, event.subject)
