import logging

import azure.functions as func

# In projects without blueprint discovery, import and register bp in function_app.py.
bp = func.Blueprint()


# Local endpoint: http://localhost:{port}/runtime/webhooks/EventGrid?functionName=FunctionName
# 7071 is the `azfunc start` default port; the actual port can differ depending on your
# configuration or start method, so substitute the port your app is running on.
@bp.function_name(name="FunctionName")
@bp.event_grid_trigger(arg_name="event")
def main(event: func.EventGridEvent) -> None:
    logging.info("Received event %s for subject %s.", event.event_type, event.subject)
