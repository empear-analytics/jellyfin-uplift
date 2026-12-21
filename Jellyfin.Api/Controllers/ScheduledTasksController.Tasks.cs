using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using MediaBrowser.Common.Api;
using MediaBrowser.Model.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Api.Controllers;

public partial class ScheduledTasksController
{
    /// <summary>
    /// Get task by id.
    /// </summary>
    /// <param name="taskId">Task Id.</param>
    /// <response code="200">Task retrieved.</response>
    /// <response code="404">Task not found.</response>
    /// <returns>An <see cref="OkResult"/> containing the task on success, or a <see cref="NotFoundResult"/> if the task could not be found.</returns>
    [HttpGet("{taskId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<TaskInfo> GetTask([FromRoute, Required] string taskId)
    {
        var task = _taskManager.ScheduledTasks.FirstOrDefault(i =>
            string.Equals(i.Id, taskId, StringComparison.OrdinalIgnoreCase));

        if (task is null)
        {
            return NotFound();
        }

        return ScheduledTaskHelpers.GetTaskInfo(task);
    }

    /// <summary>
    /// Start specified task.
    /// </summary>
    /// <param name="taskId">Task Id.</param>
    /// <response code="204">Task started.</response>
    /// <response code="404">Task not found.</response>
    /// <returns>An <see cref="NoContentResult"/> on success, or a <see cref="NotFoundResult"/> if the file could not be found.</returns>
    [HttpPost("Running/{taskId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult StartTask([FromRoute, Required] string taskId)
    {
        var task = _taskManager.ScheduledTasks.FirstOrDefault(o =>
            o.Id.Equals(taskId, StringComparison.OrdinalIgnoreCase));

        if (task is null)
        {
            return NotFound();
        }

        _taskManager.Execute(task, new TaskOptions());
        return NoContent();
    }

    /// <summary>
    /// Stop specified task.
    /// </summary>
    /// <param name="taskId">Task Id.</param>
    /// <response code="204">Task stopped.</response>
    /// <response code="404">Task not found.</response>
    /// <returns>An <see cref="OkResult"/> on success, or a <see cref="NotFoundResult"/> if the file could not be found.</returns>
    [HttpDelete("Running/{taskId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult StopTask([FromRoute, Required] string taskId)
    {
        var task = _taskManager.ScheduledTasks.FirstOrDefault(o =>
            o.Id.Equals(taskId, StringComparison.OrdinalIgnoreCase));

        if (task is null)
        {
            return NotFound();
        }

        _taskManager.Cancel(task);
        return NoContent();
    }

    /// <summary>
    /// Update specified task triggers.
    /// </summary>
    /// <param name="taskId">Task Id.</param>
    /// <param name="triggerInfos">Triggers.</param>
    /// <response code="204">Task triggers updated.</response>
    /// <response code="404">Task not found.</response>
    /// <returns>An <see cref="OkResult"/> on success, or a <see cref="NotFoundResult"/> if the file could not be found.</returns>
    [HttpPost("{taskId}/Triggers")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult UpdateTask(
        [FromRoute, Required] string taskId,
        [FromBody, Required] TaskTriggerInfo[] triggerInfos)
    {
        var task = _taskManager.ScheduledTasks.FirstOrDefault(o =>
            o.Id.Equals(taskId, StringComparison.OrdinalIgnoreCase));
        if (task is null)
        {
            return NotFound();
        }

        task.Triggers = triggerInfos;
        return NoContent();
    }
}
